<#
À lancer sur le PC de développement (Rust, Flutter et Inno Setup 6) :
  powershell -ExecutionPolicy Bypass -File apps\server\windows\build.ps1
Produit apps\server\dist\EECC-Serveur-Installateur.exe, qui contient tout : Python, Django,
ffmpeg, la passerelle et la console. Le PC serveur n'a rien d'autre à installer.
#>
param(
    # Dossier « site-packages » contenant Django et Waitress. Sans lui, ils sont téléchargés.
    [string]$Paquets = '',
    [string]$Ffmpeg = '',
    [switch]$Essai
)
$ErrorActionPreference = 'Stop'
$server = Split-Path -Parent $PSScriptRoot
$apps = Split-Path -Parent $server
$console = Join-Path $apps 'server_console'
$dist = Join-Path $server 'dist\eecc-server'

if (-not $Ffmpeg) {
    $Ffmpeg = Join-Path $apps 'studio_native\third_party\ffmpeg\ffmpeg.exe'
    if (-not (Test-Path $Ffmpeg)) { $Ffmpeg = (Get-Command ffmpeg -ErrorAction SilentlyContinue).Source }
}
if (-not $Ffmpeg -or -not (Test-Path $Ffmpeg)) { throw 'ffmpeg introuvable : indiquez -Ffmpeg.' }
$iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:USERPROFILE\develop\InnoSetup6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 introuvable (https://jrsoftware.org/isdl.php).' }

Write-Host '1/4  Passerelle Rust'
$toolchain = 'stable-x86_64-pc-windows-gnu'
$tools = Join-Path $env:USERPROFILE ".rustup\toolchains\$toolchain\lib\rustlib\x86_64-pc-windows-gnu\bin\self-contained"
$env:PATH = "$tools;$env:PATH"
Push-Location (Join-Path $server 'gateway')
try {
    cargo "+$toolchain" build --release
    if ($LASTEXITCODE -ne 0) { throw 'La passerelle n''a pas compilé.' }
} finally { Pop-Location }

Write-Host '2/4  Console Flutter'
Push-Location $console
try {
    flutter pub get
    flutter build web --release --no-web-resources-cdn --base-href /console/
    if ($LASTEXITCODE -ne 0) { throw 'La console n''a pas compilé.' }
} finally { Pop-Location }

Write-Host '3/4  Assemblage'
if (Test-Path $dist) { Remove-Item -Recurse -Force $dist }
New-Item -ItemType Directory -Force "$dist\runtime\DLLs", "$dist\runtime\Lib\site-packages", "$dist\bin" | Out-Null

# Python : une copie de celui du PC, sans ce qui ne sert pas au serveur.
$python = (& py -3 -c 'import sys; print(sys.base_prefix)')
if (-not $python) { throw 'Python est introuvable.' }
$version = (& py -3 -c 'import sys; print(''%d%d'' % sys.version_info[:2])')
if (-not $version) { throw 'Version de Python illisible.' }
foreach ($name in 'python.exe', 'pythonw.exe', 'python3.dll', "python$version.dll", 'vcruntime140.dll',
    'vcruntime140_1.dll', 'LICENSE.txt') {
    Copy-Item "$python\$name" "$dist\runtime"
}
Get-ChildItem "$python\DLLs" -File | Where-Object { $_.Name -notmatch '^(_tkinter|tcl|tk|_test|xxlimited)' } |
    Copy-Item -Destination "$dist\runtime\DLLs"
$skip = 'test', 'tests', 'idlelib', 'tkinter', 'turtledemo', 'ensurepip', 'site-packages', '__pycache__', 'venv', 'pydoc_data'
Get-ChildItem "$python\Lib" | Where-Object { $skip -notcontains $_.Name } |
    Copy-Item -Destination "$dist\runtime\Lib" -Recurse
if (-not $Paquets) {
    & py -3 -m pip install --target "$dist\runtime\Lib\site-packages" -r "$server\requirements.txt"
    if ($LASTEXITCODE -ne 0) { throw 'Téléchargement de Django impossible.' }
} else {
    foreach ($name in 'django', 'waitress', 'asgiref', 'sqlparse', 'tzdata') {
        Get-ChildItem $Paquets -Directory | Where-Object { $_.Name -eq $name -or $_.Name -like "$name-*.dist-info" } |
            Copy-Item -Destination "$dist\runtime\Lib\site-packages" -Recurse
    }
}
# Ce fichier fixe où Python cherche : il ignore alors tout réglage présent sur le PC.
Set-Content "$dist\runtime\python$version._pth" -Encoding ASCII -Value @('DLLs', 'Lib', 'Lib\site-packages', '..\api')

Copy-Item (Join-Path $server 'api') $dist -Recurse
Copy-Item (Join-Path $console 'build\web') (Join-Path $dist 'console') -Recurse
Get-ChildItem $dist -Recurse -Directory -Filter '__pycache__' | Remove-Item -Recurse -Force
Remove-Item -Recurse -Force "$dist\api\core\tests"
Copy-Item $Ffmpeg "$dist\bin\ffmpeg.exe"
$license = Join-Path (Split-Path -Parent $Ffmpeg) 'LICENSE.txt'
if (Test-Path $license) { Copy-Item $license "$dist\bin\LICENCE-ffmpeg.txt" }
Copy-Item (Join-Path $server 'gateway\target\release\eecc-gateway.exe'), (Join-Path $server 'README.md'),
    (Join-Path $PSScriptRoot 'superviseur.py'), (Join-Path $PSScriptRoot 'setup.ps1') $dist

Write-Host '4/4  Installateur'
$options = @("$PSScriptRoot\EeccServeur.iss", '/Qp')
if ($Essai) { $options += '/DTEST' }
& $iscc @options
if ($LASTEXITCODE -ne 0) { throw 'L''installateur n''a pas été créé.' }
Get-ChildItem (Join-Path $server 'dist') -Filter 'EECC-Serveur*.exe' |
    ForEach-Object { "{0}  ({1:N0} Mo)" -f $_.FullName, ($_.Length / 1MB) }
