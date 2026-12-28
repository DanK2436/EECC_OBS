# Télécharge ffmpeg (version figée, Windows x64) pour l'installateur EECC Studio.
# Les binaires ne sont pas versionnés : ce script les dépose dans third_party/ffmpeg.

$ErrorActionPreference = "Stop"
$dest = Join-Path (Split-Path -Parent $PSScriptRoot) "third_party\ffmpeg"
New-Item -ItemType Directory -Force -Path $dest | Out-Null

$ffmpeg = Join-Path $dest "ffmpeg.exe"
$ffprobe = Join-Path $dest "ffprobe.exe"
if ((Test-Path $ffmpeg) -and (Test-Path $ffprobe)) {
    Write-Host "ffmpeg déjà présent : $dest"
    exit 0
}

# Versions FIGÉES, avec leur empreinte : une nouvelle version de ffmpeg a déjà empêché le
# direct de démarrer. Pour changer de version, mettre à jour l'adresse ET l'empreinte, puis
# vérifier avec les tests « FfmpegPipelineTests ».
$sources = @(
    @{ Url = "https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip"
       Sha256 = "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd" },
    @{ Url = "https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/autobuild-2026-11-30-12-45/ffmpeg-n8.1.3-1018-g945159fc5b-win64-gpl-8.1.zip"
       Sha256 = "69f58130894c67902d03a475cc3faec8ed621118f803b32a954d430035762264" }
)
$zip = Join-Path $env:TEMP "eecc-ffmpeg-essentials.zip"
$extract = Join-Path $env:TEMP "eecc-ffmpeg-extract"
$downloaded = $false
foreach ($source in $sources) {
    Write-Host "Téléchargement de ffmpeg depuis $($source.Url)"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    & curl.exe -L --fail --retry 3 --retry-all-errors --connect-timeout 30 --max-time 900 -o $zip $source.Url
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $zip)) { continue }
    $hash = (Get-FileHash -Path $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $source.Sha256) {
        Write-Warning "Empreinte inattendue ($hash) : fichier ignoré."
        continue
    }
    $downloaded = $true
    break
}
if (-not $downloaded) { throw "Le téléchargement de ffmpeg a échoué (ou l'empreinte ne correspond pas)." }
if (Test-Path $extract) { Remove-Item $extract -Recurse -Force }
Expand-Archive -Path $zip -DestinationPath $extract -Force

$found = Get-ChildItem -Path $extract -Recurse -Filter "ffmpeg.exe" | Select-Object -First 1
if ($null -eq $found) { throw "ffmpeg.exe est absent de l'archive." }
$bin = $found.DirectoryName
Get-ChildItem -Path $bin -File | Where-Object { $_.Extension -match '^\.(exe|dll)$' } | ForEach-Object {
    Copy-Item $_.FullName (Join-Path $dest $_.Name) -Force
}
if (-not (Test-Path $ffprobe)) { throw "ffprobe.exe est absent de l'archive." }
Get-ChildItem -Path $extract -Recurse -File | Where-Object { $_.Name -like "LICENSE*" -or $_.Name -eq "COPYING*" } | Select-Object -First 1 | ForEach-Object {
    Copy-Item $_.FullName (Join-Path $dest $_.Name) -Force
}
Write-Host "ffmpeg installé dans $dest"
