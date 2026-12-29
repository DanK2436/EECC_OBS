#!/usr/bin/env python3
"""
Générateur hors-ligne d'audio biblique (LSG) à partir des 4 voix EECC :
  - Soeur Flora.wav  (12 livres)
  - Soeur Ketsia.wav (12 livres)
  - Soeur Ruth.wav   (12 livres)
  - Frère Kanne.wav  (30 livres)
(échantillons WAV mono 22,05 kHz ; à défaut, les .ogg d'origine sont convertis)
Total = 66 livres répartis de façon mélangée (aucun livre consécutif avec la même voix),
selon apps/tv_mobile/assets/bible/bible_voice_map.json.

Chaque chapitre est lu avec la voix clonée (Coqui XTTS-v2) et enregistré en WAV
(PCM 16 bits, mono, 24 kHz) :
    <sortie>/<voice_id>/<book_key>/<chapitre>.wav
Seul le texte des versets est lu, précédé de « <livre>, chapitre <n>. »
(« Premier livre de Samuel », « Psaume 23 »…) : ni les numéros de versets ni les
références entre parenthèses ne sont prononcés.
Taille : environ 48 Ko par seconde, soit 12 à 13 Go pour la Bible entière
(le plus long chapitre, Psaume 119, fait environ 45 Mo).
Avec --upload, chaque chapitre est envoyé dans le bucket Supabase « bible-audio »,
où EECC TV le télécharge puis le garde sur le téléphone pour l'écoute hors-ligne.

Prérequis (sur le PC qui génère, ou dans scripts/bible_voices_colab.ipynb) :
  - Python 3.11 ou plus récent avec coqui-tts (suite maintenue de Coqui TTS) :
      py -3.11 -m venv .venv-tts
      .venv-tts\\Scripts\\activate
      pip install torch torchaudio torchcodec      (torchcodec : dès PyTorch 2.9)
      pip install coqui-tts
  - Variable COQUI_TOS_AGREED=1 (acceptation de la licence du modèle XTTS-v2)
  - ffmpeg (apps/studio_native/third_party/ffmpeg/ffmpeg.exe ou dans le PATH)
  - Une carte graphique NVIDIA est fortement conseillée : la Bible entière fait
    environ 75 heures d'audio. Sur processeur seul, comptez plusieurs jours.
  - Licence : le modèle XTTS-v2 est sous Coqui Public Model License (usage non
    commercial). Les personnes dont la voix est clonée doivent avoir donné leur accord.

Exemples :
  python scripts/clone_bible_voices.py --dry-run
  python scripts/clone_bible_voices.py --books Genesis John --upload
  python scripts/clone_bible_voices.py --upload            # Bible entière, reprend où il s'est arrêté
  python scripts/clone_bible_voices.py --upload-only       # renvoie les .wav déjà générés
L'envoi lit SUPABASE_URL et SUPABASE_SERVICE_ROLE_KEY dans l'environnement ou le fichier .env.
"""

import argparse
import json
import os
import re
import subprocess
import sys
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
VOICE_DIR = ROOT / "Remarques & Améliorations" / "Application EECC TV" / "Bible" / "Audio"
LSG_PATH = ROOT / "apps" / "tv_mobile" / "assets" / "bible" / "LSG.json"
VOICE_MAP_PATH = ROOT / "apps" / "tv_mobile" / "assets" / "bible" / "bible_voice_map.json"
FFMPEG_PATH = ROOT / "apps" / "studio_native" / "third_party" / "ffmpeg" / "ffmpeg.exe"
BUCKET = "bible-audio"

VOICE_NAMES = {
    "flora": "Soeur Flora",
    "ketsia": "Soeur Ketsia",
    "ruth": "Soeur Ruth",
    "kanne": "Frère Kanne",
}


def voice_sample(voice_id: str) -> Path:
    """Échantillon de la voix : le .wav s'il existe, sinon le .ogg d'origine."""
    wav = VOICE_DIR / f"{VOICE_NAMES[voice_id]}.wav"
    return wav if wav.exists() else VOICE_DIR / f"{VOICE_NAMES[voice_id]}.ogg"


VOICE_FILES = {vid: voice_sample(vid) for vid in VOICE_NAMES}


# Les livres numérotés se disent « Premier livre de Samuel », pas « un Samuel ».
NUMBERED_BOOKS = {  # nom : (suite du titre, mot féminin)
    "Samuel": ("livre de Samuel", False),
    "Rois": ("livre des Rois", False),
    "Chroniques": ("livre des Chroniques", False),
    "Corinthiens": ("épître aux Corinthiens", True),
    "Thessaloniciens": ("épître aux Thessaloniciens", True),
    "Timothée": ("épître à Timothée", True),
    "Pierre": ("épître de Pierre", True),
    "Jean": ("épître de Jean", True),
}

# Le texte LSG garde la numérotation hébraïque : « (7:26) », « (63:19b) » ou « (5:21 … ».
VERSE_REFERENCE = re.compile(r"\(?\b\d+\s*:\s*\d+[a-z]?\b\)?")


def spoken_title(book_fr: str, chapter_num: str) -> str:
    """Annonce du chapitre, telle qu'un lecteur la dirait."""
    number, _, name = book_fr.partition(" ")
    if number in ("1", "2", "3") and name in NUMBERED_BOOKS:
        rest, feminine = NUMBERED_BOOKS[name]
        first = "Première" if feminine else "Premier"
        rank = {"1": first, "2": "Deuxième", "3": "Troisième"}[number]
        return f"{rank} {rest}, chapitre {chapter_num}."
    if book_fr == "Psaumes":
        return f"Psaume {chapter_num}."
    return f"{book_fr}, chapitre {chapter_num}."


def spoken_verse(text: str) -> str:
    """Texte d'un verset sans les références ni les crochets."""
    text = VERSE_REFERENCE.sub(" ", text).replace("[", "").replace("]", "")
    return " ".join(text.split())


def chapter_title_and_body(book_fr: str, chapter_num: str, verses_dict: dict):
    """(« Livre, chapitre N. », texte des versets) : l'annonce est lue à part."""
    sorted_nums = sorted(verses_dict.keys(), key=lambda x: int(x))
    # Texte seul : le numéro du verset (la clé) n'est jamais lu.
    body = " ".join(spoken_verse(verses_dict[num]) for num in sorted_nums)
    return spoken_title(book_fr, chapter_num), body


def build_chapter_text(book_fr: str, chapter_num: str, verses_dict: dict) -> str:
    title, body = chapter_title_and_body(book_fr, chapter_num, verses_dict)
    return f"{title} {body}"


# XTTS-v2 tronque l'audio d'un morceau de plus de 273 caractères en français.
# On découpe donc nous-mêmes : d'abord par phrase, puis aux « ; », « : » et
# « , », et en dernier recours entre deux mots.
MAX_CHUNK_CHARS = 200


def _split_long(text: str, limit: int) -> list:
    if len(text) <= limit:
        return [text]
    for sep in ("; ", ": ", ", "):
        parts = text.split(sep)
        if len(parts) > 1:
            chunks, cur = [], ""
            for i, part in enumerate(parts):
                piece = part + (sep.strip() if i < len(parts) - 1 else "")
                if cur and len(cur) + 1 + len(piece) > limit:
                    chunks.append(cur)
                    cur = piece
                else:
                    cur = f"{cur} {piece}".strip()
            if cur:
                chunks.append(cur)
            if all(len(c) <= limit for c in chunks):
                return chunks
            return [sub for c in chunks for sub in _split_long(c, limit)]
    words, chunks, cur = text.split(), [], ""
    for w in words:
        if cur and len(cur) + 1 + len(w) > limit:
            chunks.append(cur)
            cur = w
        else:
            cur = f"{cur} {w}".strip()
    return chunks + ([cur] if cur else [])


def split_for_xtts(text: str, limit: int = MAX_CHUNK_CHARS) -> list:
    """Morceaux de moins de `limit` caractères, coupés aux pauses naturelles."""
    sentences = [s.strip() for s in re.split(r"(?<=[.!?…])\s+", text) if s.strip()]
    chunks, cur = [], ""
    for sentence in sentences:
        for piece in _split_long(sentence, limit):
            if cur and len(cur) + 1 + len(piece) > limit:
                chunks.append(cur)
                cur = piece
            else:
                cur = f"{cur} {piece}".strip()
    return chunks + ([cur] if cur else [])


def speaking_span(wav, sr: int) -> float:
    """Durée entre le premier et le dernier mot (silences du début et de la fin retirés).

    Les pauses entre les phrases sont gardées, aussi bien pour l'échantillon que
    pour la voix clonée : on compare donc deux débits de lecture comparables.
    Le niveau de référence est le 95e centile (et non le maximum), pour qu'un
    simple clic ou pic de saturation ne fausse pas la mesure.
    """
    import numpy as np
    wav = np.asarray(wav, dtype=np.float32).squeeze()
    frame = max(1, int(0.03 * sr))
    n = len(wav) // frame
    if n == 0:
        return len(wav) / sr
    rms = np.sqrt((wav[: n * frame].reshape(n, frame) ** 2).mean(axis=1) + 1e-12)
    active = np.nonzero(rms > np.percentile(rms, 95) * 10 ** (-30 / 20))[0]
    if len(active) == 0:
        return len(wav) / sr
    return float((active[-1] - active[0] + 1) * frame / sr)


def trim_silence(wav, sr: int, keep: float = 0.05):
    """Retire le silence au début et à la fin d'un morceau (en gardant 50 ms)."""
    import numpy as np
    wav = np.asarray(wav, dtype=np.float32).squeeze()
    frame = max(1, int(0.02 * sr))
    n = len(wav) // frame
    if n == 0:
        return wav
    rms = np.sqrt((wav[: n * frame].reshape(n, frame) ** 2).mean(axis=1) + 1e-12)
    active = np.nonzero(rms > np.percentile(rms, 95) * 10 ** (-40 / 20))[0]
    if len(active) == 0:
        return wav
    pad = int(keep * sr)
    start = max(0, active[0] * frame - pad)
    end = min(len(wav), (active[-1] + 1) * frame + pad)
    return wav[start:end]


class VoiceEngine:
    """Voix clonées XTTS-v2, au plus près des échantillons.

    - Référence : l'échantillon entier, nettoyé (bruit, saturation, volume),
      calculée une seule fois par voix.
    - XTTS lit toujours à sa vitesse naturelle (1,0) : son réglage de vitesse
      étire le son et crée des grésillements, et il aplatit l'intonation.
    - Rythme posé : Whisper mesure le débit réel de la personne sur son
      échantillon ; on ralentit ensuite le chapitre entier avec ffmpeg (atempo,
      sans changer la hauteur de la voix, 15 % au plus) et on allonge les pauses
      entre les phrases pour le reste. Mesures gardées dans
      <sortie>/_voices/speeds_v2.json.
    """

    CALIBRATION = ("L'Éternel est mon berger: je ne manquerai de rien. Il me fait reposer dans "
                   "de verts pâturages, il me dirige près des eaux paisibles. Il restaure mon âme, "
                   "il me conduit dans les sentiers de la justice, à cause de son nom.")

    def __init__(self, tts, speakers: dict, out_root: Path, speed: str, temperature: float):
        self.model = tts.synthesizer.tts_model
        self.sr = tts.synthesizer.output_sample_rate
        self.speakers = speakers
        self.temperature = temperature
        self.speed_arg = speed
        # v2 : nouvelle méthode de mesure (l'ancien fichier speeds.json est ignoré).
        self.speed_file = out_root / "_voices" / "speeds_v2.json"
        self._latents = {}
        self._speeds = {}
        self._unmeasured = set()
        if self.speed_file.exists():
            self._speeds = json.loads(self.speed_file.read_text(encoding="utf-8"))

    def _conditioning(self, voice_id: str):
        if voice_id not in self._latents:
            import librosa
            ref = str(self.speakers[voice_id])
            duration = librosa.get_duration(path=ref)
            self._latents[voice_id] = self.model.get_conditioning_latents(
                audio_path=[ref],
                max_ref_length=int(duration) + 1,  # tout l'échantillon pour le timbre
                gpt_cond_len=30,
                gpt_cond_chunk_len=4,
                sound_norm_refs=True,  # échantillons proches de la saturation
            )
        return self._latents[voice_id]

    def _say(self, voice_id: str, text: str, speed: float = 1.0):
        import numpy as np
        gpt_latent, speaker_embedding = self._conditioning(voice_id)
        out = self.model.inference(text, "fr", gpt_latent, speaker_embedding,
                                   temperature=self.temperature, speed=speed,
                                   enable_text_splitting=False)
        wav = out["wav"]
        if hasattr(wav, "cpu"):
            wav = wav.cpu().numpy()
        return np.asarray(wav, dtype=np.float32).squeeze()

    MIN_TEMPO = 0.85      # ralentissement ffmpeg maximal (au-delà, la voix traîne)
    BASE_PAUSE = 0.45     # secondes entre deux phrases, après ralentissement
    MAX_PAUSE = 1.0
    TITLE_PAUSE = 0.7     # après « Livre, chapitre N. »

    def pace_for(self, voice_id: str):
        """(tempo ffmpeg, pause entre phrases) pour lire au rythme de l'échantillon."""
        if self.speed_arg != "auto":
            return min(1.2, max(self.MIN_TEMPO, float(self.speed_arg))), self.BASE_PAUSE
        if voice_id not in self._speeds and voice_id not in self._unmeasured:
            try:
                self._measure(voice_id)
            except Exception as error:  # mesure facultative : elle ne doit pas arrêter la génération
                self._unmeasured.add(voice_id)
                print(f"[rythme] mesure impossible pour {VOICE_NAMES[voice_id]} ({error}) : rythme par défaut")
        rates = self._speeds.get(voice_id)
        if rates is None:
            return 0.92, self.BASE_PAUSE
        sample_rate, clone_rate = rates["sample_chars_per_s"], rates["clone_chars_per_s_at_1"]
        # Une lecture à voix haute tourne entre 4 et 25 caractères par seconde.
        if not (4 <= sample_rate <= 25 and 8 <= clone_rate <= 25):
            print(f"[rythme] mesure douteuse pour {VOICE_NAMES[voice_id]} "
                  f"({sample_rate:.1f} / {clone_rate:.1f} car/s) : rythme par défaut")
            return 0.92, self.BASE_PAUSE
        ratio = sample_rate / clone_rate
        tempo = round(min(1.0, max(self.MIN_TEMPO, ratio)), 3)
        pause = self.BASE_PAUSE
        if ratio < self.MIN_TEMPO:
            pause = round(min(self.MAX_PAUSE, self.BASE_PAUSE * self.MIN_TEMPO / ratio), 2)
        print(f"[rythme] {VOICE_NAMES[voice_id]} : échantillon {sample_rate:.1f} car/s, "
              f"voix clonée {clone_rate:.1f} car/s -> tempo {tempo}, pauses {pause} s")
        return tempo, pause

    def _measure(self, voice_id: str) -> dict:
        import librosa
        import torch
        from transformers import pipeline
        asr = pipeline("automatic-speech-recognition", model="openai/whisper-small",
                       device=0 if torch.cuda.is_available() else -1)
        ref = str(self.speakers[voice_id])
        ref_wav, ref_sr = librosa.load(ref, sr=16000)
        transcript = asr({"raw": ref_wav, "sampling_rate": ref_sr}, chunk_length_s=30,
                         generate_kwargs={"language": "french", "task": "transcribe"})["text"].strip()
        sample_rate = len(transcript) / max(speaking_span(ref_wav, ref_sr), 1.0)

        calib = self._say(voice_id, self.CALIBRATION, 1.0)
        clone_rate = len(self.CALIBRATION) / max(speaking_span(calib, self.sr), 1.0)

        self._speeds[voice_id] = {"sample_chars_per_s": round(sample_rate, 2),
                                  "clone_chars_per_s_at_1": round(clone_rate, 2),
                                  "transcript": transcript}
        self.speed_file.parent.mkdir(parents=True, exist_ok=True)
        self.speed_file.write_text(json.dumps(self._speeds, ensure_ascii=False, indent=1), encoding="utf-8")
        return self._speeds[voice_id]

    def synthesize_chapter(self, voice_id: str, title: str, body: str, out_path: Path) -> float:
        """Lit l'annonce puis le texte, morceau par morceau, et assemble le chapitre.

        Renvoie le tempo à appliquer ensuite avec ffmpeg (encode_wav).
        Les pauses sont posées avant le ralentissement : on les divise par le
        tempo pour qu'elles aient la bonne durée une fois le chapitre ralenti.
        """
        import numpy as np
        tempo, pause_s = self.pace_for(voice_id)

        def silence(seconds: float):
            return np.zeros(int(seconds * tempo * self.sr), dtype=np.float32)

        parts = [trim_silence(self._say(voice_id, title), self.sr), silence(self.TITLE_PAUSE)]
        for chunk in split_for_xtts(body):
            parts += [trim_silence(self._say(voice_id, chunk), self.sr), silence(pause_s)]
        import soundfile as sf
        sf.write(str(out_path), np.concatenate(parts), self.sr, subtype="PCM_16")
        return tempo


def run_ffmpeg(ffmpeg_bin: str, args: list) -> None:
    subprocess.run([ffmpeg_bin, "-y", *args], check=True,
                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def encode_wav(raw_wav: Path, wav_out: Path, ffmpeg_bin: str, tempo: float = 1.0) -> None:
    """WAV PCM 16 bits mono 24 kHz ; ralentit sans changer la hauteur (atempo)."""
    wav_out.parent.mkdir(parents=True, exist_ok=True)
    filters = ["highpass=f=60"]
    if abs(tempo - 1.0) > 0.005:
        filters.append(f"atempo={tempo:.3f}")
    filters.append("alimiter=limit=0.95:level=disabled")
    # Écrit à côté puis renommé : une coupure de Colab ne laisse jamais un chapitre
    # tronqué, qui serait ensuite pris pour terminé.
    partial = wav_out.with_name(f"{wav_out.stem}.part.wav")
    run_ffmpeg(ffmpeg_bin, ["-i", str(raw_wav), "-af", ",".join(filters), "-c:a", "pcm_s16le",
                            "-ac", "1", "-ar", "24000", str(partial)])
    os.replace(partial, wav_out)


# Nettoyage des échantillons avant le clonage : XTTS reproduit le souffle, les
# bruits de fond et la saturation de la référence (grésillements à l'arrivée).
REFERENCE_FILTERS = ",".join([
    "highpass=f=70",            # grondements, souffle de micro
    "lowpass=f=10000",
    "afftdn=nr=12:nf=-30",      # réduction de bruit de fond
    "dynaudnorm=f=200:g=11",    # volume régulier
    "alimiter=limit=0.8:level=disabled",  # plus de pics saturés
])


def prepare_speaker_wavs(work_dir: Path, ffmpeg_bin: str) -> dict:
    """Échantillons nettoyés, en WAV mono 22,05 kHz (référence de XTTS)."""
    out = {}
    for vid, src in VOICE_FILES.items():
        dst = work_dir / "_voices" / f"{vid}_clean.wav"
        if not dst.exists():
            dst.parent.mkdir(parents=True, exist_ok=True)
            run_ffmpeg(ffmpeg_bin, ["-i", str(src), "-af", REFERENCE_FILTERS,
                                    "-ac", "1", "-ar", "22050", "-c:a", "pcm_s16le", str(dst)])
        out[vid] = dst
    return out


def load_env() -> dict:
    env = dict(os.environ)
    env_file = ROOT / ".env"
    if env_file.exists():
        for line in env_file.read_text(encoding="utf-8").splitlines():
            line = line.strip()
            if line and not line.startswith("#") and "=" in line:
                k, v = line.split("=", 1)
                env.setdefault(k.strip(), v.strip().strip('"').strip("'"))
    return env


class Uploader:
    def __init__(self) -> None:
        env = load_env()
        self.url = (env.get("SUPABASE_URL") or env.get("NEXT_PUBLIC_SUPABASE_URL") or "").rstrip("/")
        self.key = env.get("SUPABASE_SERVICE_ROLE_KEY") or ""
        if not self.url or not self.key:
            raise SystemExit("[ERREUR] SUPABASE_URL et SUPABASE_SERVICE_ROLE_KEY sont requis pour --upload.")

    def _object_path(self, voice_id: str, book_key: str, chapter: str) -> str:
        return "/".join(urllib.parse.quote(p) for p in (voice_id, book_key, f"{chapter}.wav"))

    def exists(self, voice_id: str, book_key: str, chapter: str) -> bool:
        req = urllib.request.Request(
            f"{self.url}/storage/v1/object/public/{BUCKET}/{self._object_path(voice_id, book_key, chapter)}",
            method="HEAD")
        try:
            with urllib.request.urlopen(req, timeout=30) as res:
                return res.status == 200
        except urllib.error.HTTPError:
            return False

    def upload(self, file_path: Path, voice_id: str, book_key: str, chapter: str) -> None:
        req = urllib.request.Request(
            f"{self.url}/storage/v1/object/{BUCKET}/{self._object_path(voice_id, book_key, chapter)}",
            data=file_path.read_bytes(),
            method="POST",
            headers={
                "Authorization": f"Bearer {self.key}",
                "apikey": self.key,
                "Content-Type": "audio/wav",
                "x-upsert": "true",
                "cache-control": "31536000",
            })
        try:
            with urllib.request.urlopen(req, timeout=600):
                pass
        except urllib.error.HTTPError as e:
            raise SystemExit(f"[ERREUR] Envoi {voice_id}/{book_key}/{chapter}.wav : "
                             f"{e.code} {e.read().decode('utf-8', 'replace')}")


def main() -> int:
    parser = argparse.ArgumentParser(description="Clonage vocal hors-ligne pour la Bible EECC TV")
    parser.add_argument("--output", default=str(ROOT / "build" / "bible_audio"), help="Dossier de sortie audio")
    parser.add_argument("--books", nargs="*", help="Limiter à certains livres (ex: Genesis John)")
    parser.add_argument("--dry-run", action="store_true", help="Vérifie uniquement la répartition et les fichiers")
    parser.add_argument("--upload", action="store_true", help="Envoie chaque chapitre dans le bucket bible-audio")
    parser.add_argument("--upload-only", action="store_true", help="N'envoie que les .wav déjà générés")
    parser.add_argument("--overwrite", action="store_true",
                        help="Régénère les chapitres déjà présents (ex. après un réglage de la voix)")
    parser.add_argument("--speed", default="auto",
                        help="Vitesse de lecture : 'auto' (calée sur le débit de chaque échantillon) "
                             "ou un nombre, ex. 0.85")
    parser.add_argument("--temperature", type=float, default=0.75,
                        help="Expressivité de la voix (0.75 par défaut ; plus bas = plus monotone)")
    args = parser.parse_args()

    with open(LSG_PATH, "r", encoding="utf-8") as f:
        lsg = json.load(f)
    with open(VOICE_MAP_PATH, "r", encoding="utf-8") as f:
        voice_map = json.load(f)

    for vid, vpath in VOICE_FILES.items():
        if not vpath.exists():
            print(f"[ERREUR] Échantillon vocal introuvable: {vpath}", file=sys.stderr)
            return 1

    print(f"Échantillons trouvés : {len(VOICE_FILES)} voix "
          f"({', '.join(p.name for p in VOICE_FILES.values())}).")
    print(f"Livres mappés : {len(voice_map['books'])}")

    if args.dry_run:
        return 0

    out_root = Path(args.output)
    books_obj = lsg["books"]
    uploader = Uploader() if (args.upload or args.upload_only) else None
    ffmpeg_bin = str(FFMPEG_PATH if FFMPEG_PATH.exists() else "ffmpeg")

    tts = speakers = None
    if not args.upload_only:
        try:
            from TTS.api import TTS
            import torch
        except ImportError:
            print("[INFO] Installez Coqui XTTS-v2 : pip install torch torchaudio torchcodec coqui-tts "
                  "(Python 3.11 ou plus récent)", file=sys.stderr)
            return 2
        device = "cuda" if torch.cuda.is_available() else "cpu"
        if device == "cpu":
            print("[ATTENTION] Pas de carte graphique CUDA : la génération sera très lente.")
        tts = TTS("tts_models/multilingual/multi-dataset/xtts_v2").to(device)
        speakers = prepare_speaker_wavs(out_root, ffmpeg_bin)
        engine = VoiceEngine(tts, speakers, out_root, args.speed, args.temperature)

    done = uploaded = 0
    for entry in voice_map["books"]:
        book_key = entry["book_key"]
        if args.books and book_key not in args.books:
            continue
        voice_id = entry["voice_id"]
        chapters = books_obj.get(book_key, {})

        for ch_num, verses in sorted(chapters.items(), key=lambda kv: int(kv[0])):
            wav_out = out_root / voice_id / book_key / f"{ch_num}.wav"

            if args.overwrite and not args.upload_only and wav_out.exists():
                wav_out.unlink()

            if not wav_out.exists():
                if args.upload_only:
                    continue
                wav_tmp = out_root / "_tmp" / f"{voice_id}_{book_key}_{ch_num}.raw.wav"
                wav_tmp.parent.mkdir(parents=True, exist_ok=True)
                title, body = chapter_title_and_body(entry["french_name"], ch_num, verses)
                print(f"[{entry['voice_name']}] {book_key} {ch_num} -> {wav_out.name}")
                tempo = engine.synthesize_chapter(voice_id, title, body, wav_tmp)
                encode_wav(wav_tmp, wav_out, ffmpeg_bin, tempo)
                if wav_tmp.exists():
                    wav_tmp.unlink()
                done += 1

            if uploader and not uploader.exists(voice_id, book_key, ch_num):
                uploader.upload(wav_out, voice_id, book_key, ch_num)
                uploaded += 1
                print(f"  envoyé : {voice_id}/{book_key}/{ch_num}.wav")

    print(f"Terminé : {done} chapitre(s) générés, {uploaded} envoyé(s).")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
