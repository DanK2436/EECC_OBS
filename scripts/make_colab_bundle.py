#!/usr/bin/env python3
"""
Crée build/eecc_bible_bundle.zip : les seuls fichiers dont le notebook
scripts/bible_voices_colab.ipynb a besoin (script, texte LSG, répartition des
voix et les 4 enregistrements d'origine en .ogg, 48 kHz), avec les mêmes chemins que
dans le dépôt. Les .wav du dossier n'en sont que des copies réduites à 22 kHz, dix fois
plus lourdes.

Usage : py scripts/make_colab_bundle.py
"""

import sys
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
VOICES = ROOT / "Remarques & Améliorations" / "Application EECC TV" / "Bible" / "Audio"
FILES = [
    ROOT / "scripts" / "clone_bible_voices.py",
    ROOT / "apps" / "tv_mobile" / "assets" / "bible" / "LSG.json",
    ROOT / "apps" / "tv_mobile" / "assets" / "bible" / "bible_voice_map.json",
    VOICES / "Soeur Flora.ogg",
    VOICES / "Soeur Ketsia.ogg",
    VOICES / "Soeur Ruth.ogg",
    VOICES / "Frère Kanne.ogg",
]


def main() -> int:
    missing = [str(f) for f in FILES if not f.exists()]
    if missing:
        print("[ERREUR] Fichiers introuvables :\n  " + "\n  ".join(missing), file=sys.stderr)
        return 1
    out = ROOT / "build" / "eecc_bible_bundle.zip"
    out.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(out, "w", compression=zipfile.ZIP_DEFLATED) as z:
        for f in FILES:
            z.write(f, f.relative_to(ROOT).as_posix())
    print(f"Paquet créé : {out} ({out.stat().st_size // 1024} Ko, {len(FILES)} fichiers)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
