# Régénère supabase/deploy_all.sql à partir des migrations (dans l'ordre) puis de seed.sql.
# À relancer après chaque nouvelle migration :
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build_deploy_all.ps1
# Avec -Check, le script échoue si deploy_all.sql n'est pas à jour (utile en CI).
param([switch]$Check)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$supabase = Join-Path $root "supabase"
$target = Join-Path $supabase "deploy_all.sql"

$parts = New-Object System.Collections.Generic.List[string]
$parts.Add(@"
-- ==============================================================================
-- EECC ECOSYSTEM — SCRIPT DE DÉPLOIEMENT GLOBAL (ALL-IN-ONE)
-- FICHIER GÉNÉRÉ par scripts/build_deploy_all.ps1 — ne pas modifier à la main.
-- Contenu : toutes les migrations de supabase/migrations (dans l'ordre), puis seed.sql.
--
-- À exécuter en UNE SEULE FOIS dans le SQL Editor de Supabase, sur une base VIDE.
-- Pour une base déjà installée, appliquer seulement les migrations manquantes
-- (supabase db push, ou copier les fichiers de supabase/migrations un par un).
-- ==============================================================================
"@)

$files = @(Get-ChildItem (Join-Path $supabase "migrations") -Filter *.sql | Sort-Object Name)
$files += Get-Item (Join-Path $supabase "seed.sql")
foreach ($f in $files) {
    $rel = $f.FullName.Substring($supabase.Length + 1).Replace('\', '/')
    $body = [System.IO.File]::ReadAllText($f.FullName).TrimStart([char]0xFEFF).TrimEnd()
    $parts.Add("`n-- ##############################################################################`n-- SOURCE : supabase/$rel`n-- ##############################################################################`n`n$body`n")
}

$content = ($parts -join "`n") -replace "`r`n", "`n"
$utf8 = New-Object System.Text.UTF8Encoding $false

if ($Check) {
    $current = if (Test-Path $target) { [System.IO.File]::ReadAllText($target) -replace "`r`n", "`n" } else { "" }
    if ($current -ne $content) {
        Write-Error "supabase/deploy_all.sql n'est pas à jour. Lancer scripts/build_deploy_all.ps1."
        exit 1
    }
    Write-Host "deploy_all.sql est à jour ($($files.Count) fichiers)."
    exit 0
}

[System.IO.File]::WriteAllText($target, $content, $utf8)
Write-Host "deploy_all.sql régénéré à partir de $($files.Count) fichiers."
