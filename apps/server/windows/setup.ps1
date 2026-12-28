<#
Met le serveur EECC en route après la copie des fichiers, ou le retire. Lancé par
l'installateur ; peut se relancer à la main en administrateur pour réparer.
#>
param(
    [string]$Stockage = '',
    [string]$Adresse = '',
    [string]$Donnees = "$env:ProgramData\EECC\Serveur",
    [switch]$PasDeVeille,
    [switch]$Desinstaller,
    # Essai : prépare les données sans toucher à Windows (ni tâche, ni pare-feu, ni droits).
    [switch]$SansSysteme
)
$ErrorActionPreference = 'Stop'
$app = $PSScriptRoot
$task = 'EECC Serveur'
$rule = 'EECC Serveur'
$shortcuts = @("$([Environment]::GetFolderPath('CommonDesktopDirectory'))\Console EECC.url",
    "$([Environment]::GetFolderPath('CommonPrograms'))\Console EECC.url")

if ($Desinstaller) {
    if (-not $SansSysteme) {
        Stop-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 3  # les programmes libèrent leurs fichiers
        Unregister-ScheduledTask -TaskName $task -Confirm:$false -ErrorAction SilentlyContinue
        Get-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
        foreach ($s in $shortcuts) { Remove-Item $s -Force -ErrorAction SilentlyContinue }
    }
    Remove-Item "$app\Console EECC.url" -Force -ErrorAction SilentlyContinue
    exit 0
}

New-Item -ItemType Directory -Force "$Donnees\logs", "$Donnees\webroot" | Out-Null
Start-Transcript -Path "$Donnees\logs\installation.log" -Append | Out-Null
$code = 0
try {
    $python = "$app\runtime\python.exe"
    $env:EECC_DATA = $Donnees
    try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch {}
    function Invoke-Eecc {
        # Ce que la commande affiche, erreurs comprises, va dans le journal d'installation.
        $ErrorActionPreference = 'Continue'
        & $python -X utf8 "$app\api\manage.py" eecc @args 2>&1 | ForEach-Object { Write-Host "$_" }
        if ($LASTEXITCODE -ne 0) { throw "La commande « eecc $($args[0]) » a échoué." }
    }

    $first = -not (Test-Path "$Donnees\config.json")
    if ($first) {
        if (-not $Stockage) { $Stockage = "$env:SystemDrive\EECC" }
        $port = 80
        if (Get-NetTCPConnection -LocalPort 80 -State Listen -ErrorAction SilentlyContinue) { $port = 8080 }
        if (-not $Adresse) {
            $ip = (Get-NetIPConfiguration | Where-Object IPv4DefaultGateway | Select-Object -First 1).IPv4Address.IPAddress
            $Adresse = if ($ip) { $ip } else { '127.0.0.1' }
        }
        if ($Adresse -notmatch '://') {
            $Adresse = "http://$Adresse"
            if ($port -ne 80 -and $Adresse -notmatch ':\d+$') { $Adresse = "${Adresse}:$port" }
        }
        Invoke-Eecc configure "http_port=$port" "public_url=$($Adresse.TrimEnd('/'))" `
            "files_dir=$Stockage\fichiers" "archive_dir=$Stockage\directs" "backup_dir=$Stockage\sauvegardes" `
            "live_dir=$Donnees\live"
    }
    Invoke-Eecc configure "ffmpeg=$app\bin\ffmpeg.exe" "console_dir=$app\console"
    Invoke-Eecc setup
    $config = Get-Content "$Donnees\config.json" -Raw -Encoding UTF8 | ConvertFrom-Json
    $suffix = if ($config.http_port -eq 80) { '' } else { ":$($config.http_port)" }
    $console = "[InternetShortcut]`r`nURL=http://127.0.0.1$suffix/console/`r`n"
    [IO.File]::WriteAllText("$app\Console EECC.url", $console, [Text.Encoding]::ASCII)
    # Programmes précompilés : le dossier du programme n'est pas modifiable ensuite.
    & $python -m compileall -q "$app\api" "$app\runtime\Lib\site-packages" | Out-Null

    if (-not $SansSysteme) {
        foreach ($s in $shortcuts) { [IO.File]::WriteAllText($s, $console, [Text.Encoding]::ASCII) }
        # Clés, base et copies : réservées aux administrateurs et au compte du serveur.
        icacls $Donnees /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' '*S-1-5-19:(OI)(CI)M' | Out-Null
        foreach ($folder in $config.files_dir, $config.archive_dir, $config.backup_dir) {
            # Un disque sans droits (exFAT) refuse la commande : il est alors déjà ouvert à tous.
            icacls $folder /grant '*S-1-5-19:(OI)(CI)M' | Out-Null
        }
        $action = New-ScheduledTaskAction -Execute "$app\runtime\pythonw.exe" `
            -Argument "-X utf8 `"$app\superviseur.py`" --data `"$Donnees`"" -WorkingDirectory $app
        $account = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\LOCAL SERVICE' -LogonType ServiceAccount
        # Priorité normale : une tâche passe sinon après les autres, ce qui gênerait l'encodage du direct.
        $options = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -StartWhenAvailable -Priority 4 `
            -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1)
        Register-ScheduledTask -TaskName $task -Action $action -Trigger (New-ScheduledTaskTrigger -AtStartup) `
            -Principal $account -Settings $options -Force | Out-Null
        Get-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
        New-NetFirewallRule -DisplayName $rule -Direction Inbound -Action Allow -Protocol TCP -Profile Any `
            -Program "$app\eecc-gateway.exe" | Out-Null
        if ($PasDeVeille) {
            powercfg /change standby-timeout-ac 0
            powercfg /change hibernate-timeout-ac 0
        }
        Start-ScheduledTask -TaskName $task
        $answers = $false
        foreach ($try in 1..30) {
            try {
                Invoke-RestMethod "http://127.0.0.1$suffix/health" -TimeoutSec 3 | Out-Null
                $answers = $true
                break
            } catch { Start-Sleep -Seconds 1 }
        }
        if (-not $answers) { throw "Le serveur ne répond pas. Voyez les journaux dans $Donnees\logs." }
    }
    Write-Host "Serveur prêt : $($config.public_url)"
} catch {
    Write-Host "ERREUR : $_"
    $code = 1
} finally {
    Stop-Transcript | Out-Null
}
exit $code
