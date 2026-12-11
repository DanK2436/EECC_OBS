#!/usr/bin/env python3
"""
Générateur hors-ligne d'audio biblique (LSG) à partir des 4 voix EECC :
  - Soeur Flora.ogg  (12 livres)
  - Soeur Ketsia.ogg (12 livres)
  - Soeur Ruth.ogg   (12 livres)
  - Frère Kanne.ogg  (30 livres)
Total = 66 livres répartis de façon mélangée (aucun livre consécutif avec la même voix).

Prérequis locaux recommandés :
  pip install TTS torch torchaudio pydub
  + ffmpeg (fourni dans apps/studio_native/third_party/ffmpeg/ffmpeg.exe)

Usage :
  python scripts/clone_bible_voices.py --output apps/tv_mobile/assets/bible/audio
"""

import argparse
import json
import os
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
VOICE_DIR = ROOT / "Remarques & Améliorations" / "Application EECC TV" / "Bible" / "Audio"
LSG_PATH = ROOT / "apps" / "tv_mobile" / "assets" / "bible" / "LSG.json"
VOICE_MAP_PATH = ROOT / "apps" / "tv_mobile" / "assets" / "bible" / "bible_voice_map.json"
FFMPEG_PATH = ROOT / "apps" / "studio_native" / "third_party" / "ffmpeg" / "ffmpeg.exe"

VOICE_FILES = {
    "flora": VOICE_DIR / "Soeur Flora.ogg",
    "ketsia": VOICE_DIR / "Soeur Ketsia.ogg",
    "ruth": VOICE_DIR / "Soeur Ruth.ogg",
    "kanne": VOICE_DIR / "Frère Kanne.ogg",
}


def build_chapter_text(book_fr: str, chapter_num: str, verses_dict: dict) -> str:
    sorted_nums = sorted(verses_dict.keys(), key=lambda x: int(x))
    lines = [f"{book_fr}, chapitre {chapter_num}."]
    for num in sorted_nums:
        lines.append(verses_dict[num].strip())
    return " ".join(lines)


def encode_ogg_opus(wav_path: Path, ogg_path: Path, ffmpeg_bin: str) -> None:
    ogg_path.parent.mkdir(parents=True, exist_ok=True)
    cmd = [
        ffmpeg_bin,
        "-y",
        "-i", str(wav_path),
        "-c:a", "libopus",
        "-b:a", "24k",
        "-ac", "1",
        "-ar", "24000",
        str(ogg_path),
    ]
    subprocess.run(cmd, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def main() -> int:
    parser = argparse.ArgumentParser(description="Clonage vocal hors-ligne pour la Bible EECC TV")
    parser.add_argument("--output", default=str(ROOT / "build" / "bible_audio"), help="Dossier de sortie audio")
    parser.add_argument("--books", nargs="*", help="Limiter à certains livres (ex: Genesis John)")
    parser.add_argument("--dry-run", action="store_true", help="Vérifie uniquement la répartition et les fichiers")
    args = parser.parse_args()

    with open(LSG_PATH, "r", encoding="utf-8") as f:
        lsg = json.load(f)
    with open(VOICE_MAP_PATH, "r", encoding="utf-8") as f:
        voice_map = json.load(f)

    for vid, vpath in VOICE_FILES.items():
        if not vpath.exists():
            print(f"[ERREUR] Échantillon vocal introuvable: {vpath}", file=sys.stderr)
            return 1

    print(f"Échantillons trouvés : {len(VOICE_FILES)} voix.")
    print(f"Livres mappés : {len(voice_map['books'])}")

    if args.dry_run:
        return 0

    try:
        from TTS.api import TTS
        import torch
    except ImportError:
        print(
            "[INFO] Installez Coqui XTTS-v2 dans votre environnement Python pour lancer la synthèse:\n"
            "  pip install TTS torch torchaudio",
            file=sys.stderr,
        )
        return 2

    device = "cuda" if torch.cuda.is_available() else "cpu"
    tts = TTS("tts_models/multilingual/multi-dataset/xtts_v2").to(device)
    ffmpeg_bin = str(FFMPEG_PATH if FFMPEG_PATH.exists() else "ffmpeg")
    out_root = Path(args.output)
    books_obj = lsg["books"]

    for entry in voice_map["books"]:
        book_key = entry["book_key"]
        if args.books and book_key not in args.books:
            continue
        voice_id = entry["voice_id"]
        speaker_wav = VOICE_FILES[voice_id]
        chapters = books_obj.get(book_key, {})

        for ch_num, verses in sorted(chapters.items(), key=lambda kv: int(kv[0])):
            ogg_out = out_root / voice_id / book_key / f"{ch_num}.ogg"
            if ogg_out.exists():
                continue
            wav_tmp = out_root / "_tmp" / f"{voice_id}_{book_key}_{ch_num}.wav"
            wav_tmp.parent.mkdir(parents=True, exist_ok=True)
            text = build_chapter_text(entry["french_name"], ch_num, verses)
            print(f"[{entry['voice_name']}] {book_key} {ch_num} -> {ogg_out.name}")
            tts.tts_to_file(
                text=text,
                speaker_wav=str(speaker_wav),
                language="fr",
                file_path=str(wav_tmp),
            )
            encode_ogg_opus(wav_tmp, ogg_out, ffmpeg_bin)
            if wav_tmp.exists():
                wav_tmp.unlink()

    print("Génération audio biblique terminée.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
