"""
Prépare Colab pour scripts/clone_bible_voices.py sans rien envoyer de lourd
depuis le PC : le texte LSG, la répartition des voix et les 4 échantillons
.ogg sont téléchargés depuis le dépôt GitHub public, puis les voix sont
converties en WAV mono 22,05 kHz (référence du clonage).

Dans Colab, après avoir déposé ce fichier et clone_bible_voices.py dans /content :
    %run /content/colab_setup.py
Définit WORK et OUTPUT_DIR, place le dossier courant dans WORK et accepte
la licence XTTS-v2 (COQUI_TOS_AGREED=1, usage non commercial).
"""

import os
import shutil
import subprocess
import urllib.parse
import urllib.request

REPO_RAW = "https://raw.githubusercontent.com/DanK2436/EECC_OBS/main/"
VOICE_DIR = "Remarques & Améliorations/Application EECC TV/Bible/Audio"
FILES = [
    "apps/tv_mobile/assets/bible/LSG.json",
    "apps/tv_mobile/assets/bible/bible_voice_map.json",
] + [f"{VOICE_DIR}/{name}.ogg" for name in ("Soeur Flora", "Soeur Ketsia", "Soeur Ruth", "Frère Kanne")]

WORK = "/content/eecc"
os.makedirs(os.path.join(WORK, "scripts"), exist_ok=True)

for rel in FILES:
    dst = os.path.join(WORK, rel)
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    if not os.path.exists(dst):
        url = REPO_RAW + urllib.parse.quote(rel)
        with urllib.request.urlopen(url, timeout=120) as res, open(dst, "wb") as f:
            shutil.copyfileobj(res, f)
    print(f"ok  {rel} ({os.path.getsize(dst) // 1024} Ko)")

# Le script le plus récent (format WAV) vient du PC, déposé dans /content.
shutil.copy("/content/clone_bible_voices.py", os.path.join(WORK, "scripts", "clone_bible_voices.py"))

# Échantillons en WAV mono 22,05 kHz, comme sur le PC.
for name in ("Soeur Flora", "Soeur Ketsia", "Soeur Ruth", "Frère Kanne"):
    src = os.path.join(WORK, VOICE_DIR, f"{name}.ogg")
    wav = os.path.join(WORK, VOICE_DIR, f"{name}.wav")
    if not os.path.exists(wav):
        subprocess.run(["ffmpeg", "-y", "-loglevel", "error", "-i", src,
                        "-ac", "1", "-ar", "22050", "-c:a", "pcm_s16le", wav], check=True)
    print(f"wav {name}.wav")

OUTPUT_DIR = ("/content/drive/MyDrive/EECC_bible_audio"
              if os.path.isdir("/content/drive/MyDrive") else "/content/eecc_bible_audio")
os.makedirs(OUTPUT_DIR, exist_ok=True)
os.environ["COQUI_TOS_AGREED"] = "1"
os.chdir(WORK)
print("Sortie audio :", OUTPUT_DIR)
subprocess.run(["python", "scripts/clone_bible_voices.py", "--dry-run"], check=True)
