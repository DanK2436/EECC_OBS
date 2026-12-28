<#
Installe ou met à jour le serveur EECC sur Windows. À lancer en administrateur, depuis le
dossier préparé par build.ps1.

  .\installer.ps1 -Domaine api.mon-eglise.org            première installation (HTTP, port 80)
  .\installer.ps1 -Certificat C:\EECC\data\tls\api.pfx   activer HTTPS une fois le certificat obtenu
  .\installer.ps1                                        mise à jour : les données ne changent pas

Python 3.12 ou plus récent doit être installé « pour tous les utilisateurs », et ffmpeg présent.
#>
param(
    [string]$Domaine = '',
    [string]$Certificat = '',
    [string]$Dossier = 'C:\EECC\server',
    [string]$Donnees = 'C:\EECC\data',
    [string]$Ffmpeg = ''
)
$ErrorActionPreference = 'Stop'
$source = $PSScriptRoot
$tasks = 'EECC-API', 'EECC-Passerelle', 'EECC-Copies'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole('Administrators')) {
    throw 'Ouvrez PowerShell avec « Exécuter en tant qu''administrateur ».'
}
if (-not (Test-Path (Join-Path $source 'eecc-gateway.exe'))) { throw 'Lancez ce script depuis le dossier préparé par build.ps1.' }

$python = (& py -3 -c 'import sys; print(sys.executable)' 2>$null)
if (-not $python) { $python = (Get-Command python -ErrorAction SilentlyContinue).Source }
if (-not $python) { throw 'Python est introuvable.' }
if ($python -like "$env:SystemDrive\Users\*") {
    throw "Python est installé pour un seul utilisateur ($python). Réinstallez-le « pour tous les utilisateurs »."
}
if (-not $Ffmpeg) { $Ffmpeg = (Get-Command ffmpeg -ErrorAction SilentlyContinue).Source }
if (-not $Ffmpeg -and (Test-Path (Join-Path $Dossier 'bin\ffmpeg.exe'))) { $Ffmpeg = Join-Path $Dossier 'bin\ffmpeg.exe' }
if (-not $Ffmpeg -or -not (Test-Path $Ffmpeg)) { throw 'ffmpeg est introuvable : indiquez -Ffmpeg C:\chemin\ffmpeg.exe' }

foreach ($task in $tasks) { Stop-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue }
Get-Process eecc-gateway -ErrorAction SilentlyContinue | Stop-Process -Force -Confirm:$false

Write-Host 'Copie des programmes…'
New-Item -ItemType Directory -Force $Dossier, "$Dossier\bin", $Donnees, "$Donnees\logs", "$Donnees\webroot", "$Donnees\tls" | Out-Null
foreach ($name in 'api', 'console') {
    if (Test-Path "$Dossier\$name") { Remove-Item -Recurse -Force "$Dossier\$name" }
    Copy-Item "$source\$name" $Dossier -Recurse
}
Copy-Item "$source\eecc-gateway.exe", "$source\requirements.txt" $Dossier -Force
# Les tâches tournent sous un compte limité : ffmpeg doit être dans un dossier qu'il peut lire.
foreach ($name in 'ffmpeg.exe', 'ffprobe.exe') {
    $from = Join-Path (Split-Path -Parent $Ffmpeg) $name
    $to = Join-Path "$Dossier\bin" $name
    if ((Test-Path $from) -and ($from -ne $to)) { Copy-Item $from $to -Force }
}

if (-not (Test-Path "$Dossier\venv\Scripts\python.exe")) { & $python -m venv "$Dossier\venv" }
$venv = "$Dossier\venv\Scripts\python.exe"
& $venv -m pip install --quiet --disable-pip-version-check -r "$Dossier\requirements.txt"
if ($LASTEXITCODE -ne 0) { throw 'Installation de Django impossible (connexion internet ?).' }

$env:EECC_DATA = $Donnees
function Invoke-Eecc {
    & $venv "$Dossier\api\manage.py" eecc @args
    if ($LASTEXITCODE -ne 0) { throw "La commande « eecc $($args[0]) » a échoué." }
}
$first = -not (Test-Path "$Donnees\config.json")
Invoke-Eecc setup
Invoke-Eecc configure "ffmpeg=$Dossier\bin\ffmpeg.exe" "console_dir=$Dossier\console"
if ($first) {
    $url = if ($Domaine) { "http://$Domaine" } else { 'http://127.0.0.1' }
    Invoke-Eecc configure http_port=80 "public_url=$url"
    Invoke-Eecc admin (Read-Host 'Adresse e-mail de l''administrateur')
    Write-Host 'Secret de la régie : le contenu de %APPDATA%\EECC_Studio\studio.secret du PC de la régie.'
    Invoke-Eecc studio-secret
    Write-Host 'Phrase secrète des copies de sauvegarde (12 caractères au moins). Notez-la ailleurs :'
    Write-Host 'sans elle, une copie ne peut pas être rouverte.'
    $secure = Read-Host 'Phrase' -AsSecureString
    $phrase = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))
    if ($phrase.Length -lt 12) { throw 'Phrase trop courte.' }
    [IO.File]::WriteAllText("$Donnees\backup.pass", $phrase)
}
if ($Certificat) {
    if (-not (Test-Path $Certificat)) { throw "Certificat introuvable : $Certificat" }
    if (-not $Domaine) { throw 'Indiquez aussi -Domaine (le nom inscrit dans le certificat).' }
    Invoke-Eecc configure "tls_cert=$Certificat" https_port=443 "public_url=https://$Domaine"
}

# Seuls les administrateurs et le compte des services lisent les données (clés, base, copies).
icacls $Donnees /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' '*S-1-5-19:(OI)(CI)M' | Out-Null
icacls $Dossier /grant '*S-1-5-19:(OI)(CI)RX' | Out-Null

$commands = @{
    'EECC-API'        = "`"$venv`" `"$Dossier\api\manage.py`" eecc serve >> `"$Donnees\logs\api.log`" 2>&1"
    'EECC-Passerelle' = "`"$Dossier\eecc-gateway.exe`""
    'EECC-Copies'     = "`"$venv`" `"$Dossier\api\manage.py`" eecc backup >> `"$Donnees\logs\copies.log`" 2>&1"
}
$account = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\LOCAL SERVICE' -LogonType ServiceAccount
foreach ($task in $tasks) {
    $script = "$Dossier\$task.cmd"
    [IO.File]::WriteAllText($script, "@echo off`r`nset `"EECC_DATA=$Donnees`"`r`n$($commands[$task])`r`n",
        [Text.Encoding]::GetEncoding(850))
    $action = New-ScheduledTaskAction -Execute $env:ComSpec -Argument "/c `"$script`""
    $options = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -StartWhenAvailable `
        -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1)
    $trigger = if ($task -eq 'EECC-Copies') {
        New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(5) -RepetitionInterval (New-TimeSpan -Hours 1)
    } else { New-ScheduledTaskTrigger -AtStartup }
    Register-ScheduledTask -TaskName $task -Action $action -Trigger $trigger -Principal $account -Settings $options -Force | Out-Null
}

# Seule la passerelle est joignable depuis internet (ports 80 et 443).
Get-NetFirewallRule -DisplayName 'EECC Serveur' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName 'EECC Serveur' -Direction Inbound -Action Allow -Protocol TCP `
    -LocalPort 80, 443 -Program "$Dossier\eecc-gateway.exe" | Out-Null

Start-ScheduledTask -TaskName 'EECC-API'
Start-ScheduledTask -TaskName 'EECC-Passerelle'
Start-Sleep -Seconds 8
try {
    Invoke-RestMethod 'http://127.0.0.1/health' -TimeoutSec 10 | Out-Null
    Write-Host 'Le serveur répond.' -ForegroundColor Green
} catch {
    Write-Warning "Le serveur ne répond pas. Voyez $Donnees\logs."
}
Invoke-Eecc info
Write-Host "Console : http://127.0.0.1/console/  (la première connexion se fait ici, sur le serveur)"
