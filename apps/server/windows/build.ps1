# À lancer sur le PC de développement : prépare le dossier à copier sur le serveur.
#   powershell -ExecutionPolicy Bypass -File apps\server\windows\build.ps1
$ErrorActionPreference = 'Stop'
$server = Split-Path -Parent $PSScriptRoot
$console = Join-Path (Split-Path -Parent $server) 'server_console'
$dist = Join-Path $server 'dist\eecc-server'

Write-Host '1/3  Passerelle Rust'
$toolchain = 'stable-x86_64-pc-windows-gnu'
$tools = Join-Path $env:USERPROFILE ".rustup\toolchains\$toolchain\lib\rustlib\x86_64-pc-windows-gnu\bin\self-contained"
$env:PATH = "$tools;$env:PATH"
Push-Location (Join-Path $server 'gateway')
try {
    cargo "+$toolchain" build --release
    if ($LASTEXITCODE -ne 0) { throw 'La passerelle n''a pas compilé.' }
} finally { Pop-Location }

Write-Host '2/3  Console Flutter'
Push-Location $console
try {
    flutter pub get
    flutter build web --release --no-web-resources-cdn --base-href /console/
    if ($LASTEXITCODE -ne 0) { throw 'La console n''a pas compilé.' }
} finally { Pop-Location }

Write-Host '3/3  Assemblage'
if (Test-Path $dist) { Remove-Item -Recurse -Force $dist }
New-Item -ItemType Directory -Force $dist | Out-Null
Copy-Item (Join-Path $server 'api') $dist -Recurse
Get-ChildItem $dist -Recurse -Directory -Filter '__pycache__' | Remove-Item -Recurse -Force
Copy-Item (Join-Path $server 'requirements.txt'), (Join-Path $server 'README.md'),
    (Join-Path $PSScriptRoot 'installer.ps1'),
    (Join-Path $server 'gateway\target\release\eecc-gateway.exe') $dist
Copy-Item (Join-Path $console 'build\web') (Join-Path $dist 'console') -Recurse
Write-Host "Prêt : $dist"
Write-Host 'Copiez ce dossier sur le serveur puis lancez installer.ps1 en administrateur.'
