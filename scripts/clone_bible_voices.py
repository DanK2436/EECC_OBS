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

Chaque chapitre est lu avec la voix clonée (Coqui XTTS-v2) et enregistré en M4A
(AAC 64 kbit/s, mono, 24 kHz) :
    <sortie>/<voice_id>/<book_key>/<chapitre>.m4a
Seul le texte des versets est lu, précédé de « <livre>, chapitre <n>. »
(« Premier livre de Samuel », « Psaume 23 »…) : ni les numéros de versets ni les
références entre parenthèses ne sont prononcés.
Taille : environ 8 Ko par seconde, soit 2 à 2,5 Go pour la Bible entière.
Avec --upload, chaque chapitre est envoyé dans le bucket Supabase « bible-audio »,
où EECC TV le télécharge puis le garde sur le téléphone pour l'écoute hors-ligne.

Longue génération : --max-hours arrête proprement avant la fin d'une séance, les
chapitres déjà faits sont sautés à la reprise, et --shard 1/2 et --shard 2/2 se
partagent le travail entre deux cartes graphiques (après un --prepare-only).

Prérequis (sur le PC qui génère, ou dans scripts/bible_voices_kaggle.ipynb et
scripts/bible_voices_colab.ipynb) :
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
  python scripts/clone_bible_voices.py --sample Psalms 121     # même chapitre par les 4 voix
  python scripts/clone_bible_voices.py --books Genesis John --upload
  python scripts/clone_bible_voices.py --upload            # Bible entière, reprend où il s'est arrêté
  python scripts/clone_bible_voices.py --upload-only       # renvoie les .m4a déjà générés
  python scripts/clone_bible_voices.py --max-hours 11      # s'arrête avant la 11e heure
L'envoi lit SUPABASE_URL et SUPABASE_SERVICE_ROLE_KEY dans l'environnement ou le fichier .env.
"""

import argparse
import difflib
import json
import os
import re
import subprocess
import sys
import time
import unicodedata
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
# Format des chapitres, à garder identique à celui d'EECC TV (bible_audio_service.dart).
CHAPTER_EXTENSION = "m4a"
CHAPTER_MIME_TYPE = "audio/mp4"
AAC_BITRATE = "64k"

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
MAX_CHUNK_CHARS = 220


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


def split_sentences(text: str, limit: int = MAX_CHUNK_CHARS, shortest: int = 18) -> list:
    """Une phrase par morceau ; les très courtes (« Amen. ») restent avec leur voisine."""
    out = []
    for sentence in (s.strip() for s in re.split(r"(?<=[.!?…])\s+", text)):
        for piece in (_split_long(sentence, limit) if sentence else []):
            short = out and (len(out[-1]) < shortest or len(piece) < shortest)
            if short and len(out[-1]) + 1 + len(piece) <= limit:
                out[-1] = f"{out[-1]} {piece}"
            else:
                out.append(piece)
    return out


def stretch(wav, sr: int, tempo: float, ffmpeg_bin: str):
    """Ralentit un morceau sans changer la hauteur (ffmpeg atempo, sans fichier temporaire)."""
    import numpy as np
    result = subprocess.run(
        [ffmpeg_bin, "-v", "error", "-f", "f32le", "-ar", str(sr), "-ac", "1", "-i", "pipe:0",
         "-af", f"atempo={tempo:.3f}", "-f", "f32le", "pipe:1"],
        input=np.asarray(wav, dtype=np.float32).tobytes(), capture_output=True, check=True)
    return np.frombuffer(result.stdout, dtype=np.float32).copy()


def xtts_text(chunk: str) -> str:
    """Texte tel qu'XTTS le lit bien.

    En français, le modèle prononce parfois « point » : les points sont remplacés
    par des « ; » à l'intérieur et retirés à la fin. Guillemets et tirets retirés.
    """
    text = re.sub(r'[«»“”"]', " ", chunk)
    text = re.sub(r"\.{2,}|…", ",", text)
    text = re.sub(r"\s*[—–]\s*", ", ", text)
    text = re.sub(r"\.\s+", "; ", text)
    return " ".join(text.split()).rstrip(" .,;:")


# Mots qu'XTTS écorche parfois (« Psaume » entendu « psalm » ou « somme ») :
# orthographe de secours, envoyée à la voix seulement, un essai sur deux.
RESPELLINGS = {"Psaume": "Psôme"}


def respelled(text: str) -> str:
    for word, sound in RESPELLINGS.items():
        text = text.replace(word, sound)
    return text


def pause_after(chunk: str, sentence_pause: float) -> float:
    """Pause selon la ponctuation : une phrase découpée en son milieu ne doit pas s'arrêter."""
    end = chunk.rstrip(' »"”')[-1:]
    if end and end in ".!?…":
        return sentence_pause
    if end and end in ";:":
        return round(sentence_pause * 0.6, 3)
    if end == ",":
        return round(sentence_pause * 0.35, 3)
    return 0.06


UNITS = ("zero un deux trois quatre cinq six sept huit neuf dix onze douze treize "
         "quatorze quinze seize dix-sept dix-huit dix-neuf").split()
TENS = {2: "vingt", 3: "trente", 4: "quarante", 5: "cinquante", 6: "soixante"}


def french_number(n: int) -> str:
    """0 à 999 en toutes lettres : l'écoute écrit « 121 » ou « cent vingt et un »."""
    if n < 20:
        return UNITS[n]
    if n < 70:
        ten, unit = divmod(n, 10)
        if not unit:
            return TENS[ten]
        return f"{TENS[ten]} {'et un' if unit == 1 else UNITS[unit]}"
    if n < 80:
        return f"soixante {'et onze' if n == 71 else UNITS[n - 60]}"
    if n < 100:
        return "quatre vingt " + UNITS[n - 80] if n > 80 else "quatre vingts"
    hundreds, rest = divmod(n, 100)
    head = "cent" if hundreds == 1 else f"{UNITS[hundreds]} cent"
    return f"{head} {french_number(rest)}" if rest else head


def comparable(text: str) -> str:
    """Minuscules, sans accents ni ponctuation : pour comparer ce qui est écrit et entendu."""
    text = re.sub(r"\d+", lambda m: f" {french_number(int(m[0]))} " if len(m[0]) < 4 else m[0], text)
    text = unicodedata.normalize("NFD", text.lower().replace("œ", "oe"))
    text = "".join(c for c in text if not unicodedata.combining(c))
    return " ".join(re.sub(r"[^a-z0-9]+", " ", text).split())


def reading_score(expected: str, heard: str) -> float:
    """1 = entendu exactement comme écrit ; baisse si un mot manque ou si du son s'ajoute."""
    a, b = comparable(expected).replace(" ", ""), comparable(heard).replace(" ", "")
    return difflib.SequenceMatcher(None, a, b, autojunk=False).ratio()


def word_gaps(expected: str, heard: str) -> int:
    """Nombre de mots oubliés ou ajoutés (un mot mal orthographié ne compte pas)."""
    a, b = comparable(expected).split(), comparable(heard).split()
    opcodes = difflib.SequenceMatcher(None, a, b, autojunk=False).get_opcodes()
    return sum((i2 - i1) + (j2 - j1) for tag, i1, i2, j1, j2 in opcodes if tag in ("delete", "insert"))


def sound_bounds(duration: float, words: list, expected: str) -> tuple:
    """(début, fin) utiles : écarte le bruit qu'XTTS ajoute parfois autour du texte.

    `words` : (mot entendu, début, fin) donnés par Whisper.
    """
    timed = [w for w in words if w[1] is not None and w[2] is not None]
    if not timed:
        return 0.0, duration
    start = timed[0][1] - 0.25 if timed[0][1] > 0.6 else 0.0
    end = duration
    last = comparable(expected).split()[-1:]
    # Des « mots » entendus après le dernier mot du texte : du son en trop.
    for index in range(len(timed) - 1, max(-1, len(timed) - 5), -1):
        if comparable(timed[index][0]).split()[-1:] == last:
            if index < len(timed) - 1:
                end = min(end, timed[index][2] + 0.25)
            break
    heard_end = min(end, timed[-1][2])
    if end - heard_end > 0.6:
        end = heard_end + 0.35
    return max(0.0, start), min(duration, end)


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


def trim_silence(wav, sr: int, keep: float = 0.12):
    """Retire le silence au début et à la fin, sans manger les fins de mots."""
    import numpy as np
    wav = np.asarray(wav, dtype=np.float32).squeeze()
    frame = max(1, int(0.02 * sr))
    n = len(wav) // frame
    if n == 0:
        return wav
    rms = np.sqrt((wav[: n * frame].reshape(n, frame) ** 2).mean(axis=1) + 1e-12)
    active = np.nonzero(rms > np.percentile(rms, 95) * 10 ** (-45 / 20))[0]
    if len(active) == 0:
        return wav
    pad = int(keep * sr)
    start = max(0, active[0] * frame - pad)
    end = min(len(wav), (active[-1] + 1) * frame + pad)
    out = wav[start:end].copy()
    ramp = min(len(out) // 2, int(0.01 * sr))
    if ramp:
        out[:ramp] *= np.linspace(0, 1, ramp, dtype=np.float32)
        out[-ramp:] *= np.linspace(1, 0, ramp, dtype=np.float32)
    return out


class VoiceEngine:
    """Voix clonées XTTS-v2, au plus près des échantillons.

    - Référence : l'échantillon entier, presque intact (les débruiter les
      étouffait), longs silences raccourcis ; calculée une fois par voix.
    - Contrôle : chaque phrase produite est réécoutée par Whisper ; s'il manque
      un mot ou s'il y a du son en trop, elle est refaite (et le son ajouté coupé).
    - XTTS lit toujours à sa vitesse naturelle (1,0) : son réglage de vitesse
      étire le son et crée des grésillements, et il aplatit l'intonation.
    - Rythme posé : Whisper mesure le débit réel de la personne sur son
      échantillon ; on ralentit ensuite le chapitre entier avec ffmpeg (atempo,
      6 % au plus : au-delà le son se déforme) et on allonge les pauses
      entre les phrases pour le reste. Mesures gardées dans
      <sortie>/_voices/speeds_v3.json.
    - Voix qui s'emballent (VOICE_MAX_RATE) : lues phrase par phrase, une prise
      trop rapide est refaite et chaque phrase est ralentie selon son débit.
    """

    CALIBRATION = ("L'Éternel est mon berger: je ne manquerai de rien. Il me fait reposer dans "
                   "de verts pâturages, il me dirige près des eaux paisibles. Il restaure mon âme, "
                   "il me conduit dans les sentiers de la justice, à cause de son nom.")

    ASR_MODEL = "openai/whisper-large-v3-turbo"
    ASR_MODEL_CPU = "openai/whisper-small"   # sans carte graphique, le grand modèle est trop lent
    ATTEMPTS = 4
    GOOD_SCORE = 0.93

    def __init__(self, tts, speakers: dict, out_root: Path, speed: str, temperature: float,
                 ffmpeg_bin: str = "ffmpeg"):
        self.ffmpeg_bin = ffmpeg_bin
        self.model = tts.synthesizer.tts_model
        self.sr = tts.synthesizer.output_sample_rate
        self.speakers = speakers
        self.temperature = temperature
        self.speed_arg = speed
        # v2 : nouvelle méthode de mesure (l'ancien fichier speeds.json est ignoré).
        self.speed_file = out_root / "_voices" / "speeds_v3.json"
        self._latents = {}
        self._speeds = {}
        self._unmeasured = set()
        self._asr = None
        self.doubtful = []   # (voix, phrase, score) restées imparfaites après tous les essais
        self.retries = 0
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

    def _listener(self):
        if self._asr is None:
            import torch
            from transformers import pipeline
            gpu = torch.cuda.is_available()
            self._asr = pipeline("automatic-speech-recognition",
                                 model=self.ASR_MODEL if gpu else self.ASR_MODEL_CPU,
                                 device=0 if gpu else -1)
        return self._asr

    def _listen(self, wav):
        """(texte entendu, [(mot, début, fin)])."""
        import librosa
        audio = {"raw": librosa.resample(wav, orig_sr=self.sr, target_sr=16000), "sampling_rate": 16000}
        options = {"language": "french", "task": "transcribe"}
        result = self._listener()(dict(audio), return_timestamps="word", generate_kwargs=options)
        words = [(c["text"].strip(), *c["timestamp"]) for c in result.get("chunks", [])]
        return result["text"].strip(), words

    def _say_checked(self, voice_id: str, text: str):
        """Lit le texte, réécoute, recommence si un mot manque ou si du son s'ajoute."""
        import torch
        best = None
        max_rate = VOICE_MAX_RATE.get(voice_id)
        spellings = (xtts_text(text), respelled(xtts_text(text)))
        for attempt in range(self.ATTEMPTS):
            torch.manual_seed(1000 + attempt)
            wav = self._say(voice_id, spellings[attempt % 2])
            heard, words = self._listen(wav)
            start, end = sound_bounds(len(wav) / self.sr, words, text)
            gaps = word_gaps(text, heard)
            score = reading_score(text, heard) - 0.03 * gaps
            clip = wav[int(start * self.sr):int(end * self.sr)]
            # Prise emballée : même ralentie au maximum, elle dépasserait le débit voulu.
            excess = 0.0
            if max_rate and len(text) >= 25:
                rate = len(text) / max(speaking_span(clip, self.sr), 0.5)
                excess = max(0.0, rate * self.MIN_CHUNK_TEMPO / max_rate - 1.0)
            rank = score - 0.2 * excess
            if best is None or rank > best[0]:
                best = (rank, score, clip)
            if score >= self.GOOD_SCORE and not gaps and not excess:
                break
            self.retries += 1
        _, score, wav = best
        if score < self.GOOD_SCORE:
            self.doubtful.append((voice_id, text, round(score, 2)))
        return trim_silence(wav, self.sr)

    MIN_TEMPO = 0.94      # ralentissement ffmpeg maximal (au-delà, le son se déforme)
    MIN_CHUNK_TEMPO = 0.86  # pour une phrase emballée seulement (VOICE_MAX_RATE)
    BASE_PAUSE = 0.55     # secondes entre deux phrases, après ralentissement
    MAX_PAUSE = 0.9
    TITLE_PAUSE = 0.9     # après « Livre, chapitre N. »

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
            return 0.97, self.BASE_PAUSE
        sample_rate, clone_rate = rates["sample_chars_per_s"], rates["clone_chars_per_s_at_1"]
        # Une lecture à voix haute tourne entre 4 et 25 caractères par seconde.
        if not (4 <= sample_rate <= 25 and 8 <= clone_rate <= 25):
            print(f"[rythme] mesure douteuse pour {VOICE_NAMES[voice_id]} "
                  f"({sample_rate:.1f} / {clone_rate:.1f} car/s) : rythme par défaut")
            return 0.97, self.BASE_PAUSE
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
        asr = self._listener()
        ref = str(self.speakers[voice_id])
        ref_wav, ref_sr = librosa.load(ref, sr=16000)
        # Lecture suivie : le découpage par tranches de 30 s perdait des phrases,
        # ce qui faisait croire la personne plus lente qu'elle ne l'est.
        transcript = asr({"raw": ref_wav, "sampling_rate": ref_sr}, return_timestamps=True,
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

        Renvoie le tempo à appliquer ensuite avec ffmpeg (encode_chapter).
        Les pauses sont posées avant le ralentissement : on les divise par le
        tempo pour qu'elles aient la bonne durée une fois le chapitre ralenti.
        """
        import numpy as np
        tempo, pause_s = self.pace_for(voice_id)
        max_rate = VOICE_MAX_RATE.get(voice_id)
        # Phrase par phrase : chacune est ralentie ici, plus rien à faire ensuite.
        final_tempo = 1.0 if max_rate else tempo

        def silence(seconds: float):
            return np.zeros(int(seconds * final_tempo * self.sr), dtype=np.float32)

        def read(text: str):
            wav = self._say_checked(voice_id, text)
            if not max_rate:
                return wav
            rate = len(text) / max(speaking_span(wav, self.sr), 0.5)
            factor = min(tempo, max_rate / rate) if len(text) >= 25 else tempo
            return stretch(wav, self.sr, max(self.MIN_CHUNK_TEMPO, factor), self.ffmpeg_bin)

        parts = [read(title), silence(self.TITLE_PAUSE)]
        for chunk in (split_sentences if max_rate else split_for_xtts)(body):
            parts += [read(chunk), silence(pause_after(chunk, pause_s))]
        import soundfile as sf
        sf.write(str(out_path), np.concatenate(parts), self.sr, subtype="PCM_16")
        return final_tempo


def run_ffmpeg(ffmpeg_bin: str, args: list) -> None:
    subprocess.run([ffmpeg_bin, "-y", *args], check=True,
                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


# Volume des applications de streaming sur téléphone (-16 LUFS), sans saturation.
LOUDNESS = "I=-16:TP=-1.5:LRA=9"

# Enregistrements étouffés : un peu d'aigus pour que les mots se détachent.
VOICE_EQ = {"ketsia": "treble=g=5:f=3500"}

# Voix qui s'emballent par moments : débit maximal d'une phrase, en caractères par
# seconde. Sœur Flora disait le début d'un psaume d'une traite, à 23 car/s.
VOICE_MAX_RATE = {"flora": 17.0}


def loudness_filter(ffmpeg_bin: str, source: Path, before: list) -> str:
    """Seconde passe de loudnorm, calée sur la mesure de la première."""
    result = subprocess.run(
        [ffmpeg_bin, "-hide_banner", "-i", str(source), "-af",
         ",".join([*before, f"loudnorm={LOUDNESS}:print_format=json"]), "-f", "null", "-"],
        check=True, capture_output=True, text=True, encoding="utf-8", errors="replace")
    report = result.stderr
    measured = json.loads(report[report.rindex("{"):report.rindex("}") + 1])
    if "inf" in measured["input_i"]:
        return "anull"
    return (f"loudnorm={LOUDNESS}:linear=true:measured_I={measured['input_i']}"
            f":measured_TP={measured['input_tp']}:measured_LRA={measured['input_lra']}"
            f":measured_thresh={measured['input_thresh']}:offset={measured['target_offset']}")


def encode_chapter(raw_wav: Path, out_path: Path, ffmpeg_bin: str, tempo: float = 1.0,
                   voice_id: str = "") -> None:
    """M4A (AAC) mono 24 kHz, au bon volume ; ralentit sans changer la hauteur."""
    out_path.parent.mkdir(parents=True, exist_ok=True)
    filters = ["highpass=f=70"]
    if voice_id in VOICE_EQ:
        filters.append(VOICE_EQ[voice_id])
    if abs(tempo - 1.0) > 0.005:
        filters.append(f"atempo={tempo:.3f}")
    # Resserre les écarts entre syllabes fortes et faibles : la voix s'entend mieux.
    filters.append("acompressor=threshold=-20dB:ratio=2.5:attack=5:release=150")
    filters.append(loudness_filter(ffmpeg_bin, raw_wav, filters))
    # Écrit à côté puis renommé : une coupure de Colab ne laisse jamais un chapitre
    # tronqué, qui serait ensuite pris pour terminé.
    partial = out_path.with_name(f"{out_path.stem}.part.{CHAPTER_EXTENSION}")
    run_ffmpeg(ffmpeg_bin, ["-i", str(raw_wav), "-af", ",".join(filters), "-c:a", "aac",
                            "-b:a", AAC_BITRATE, "-ac", "1", "-ar", "24000",
                            "-movflags", "+faststart", str(partial)])
    os.replace(partial, out_path)


# Préparation des échantillons. Ils sont propres : un débruitage étouffait la voix.
# Seuls les grondements sont coupés et les longs silences raccourcis.
REFERENCE_FILTERS = ",".join([
    "highpass=f=70",
    "silenceremove=stop_periods=-1:stop_duration=0.6:stop_threshold=-50dB:stop_silence=0.3",
    "alimiter=limit=0.9:level=disabled",
])


def prepare_speaker_wavs(work_dir: Path, ffmpeg_bin: str) -> dict:
    """Échantillons préparés, en WAV mono 22,05 kHz (référence de XTTS)."""
    out = {}
    for vid, src in VOICE_FILES.items():
        dst = work_dir / "_voices" / f"{vid}_ref.wav"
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
        name = f"{chapter}.{CHAPTER_EXTENSION}"
        return "/".join(urllib.parse.quote(p) for p in (voice_id, book_key, name))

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
                "Content-Type": CHAPTER_MIME_TYPE,
                "x-upsert": "true",
                "cache-control": "31536000",
            })
        try:
            with urllib.request.urlopen(req, timeout=600):
                pass
        except urllib.error.HTTPError as e:
            raise SystemExit(f"[ERREUR] Envoi {voice_id}/{book_key}/{chapter}.{CHAPTER_EXTENSION} : "
                             f"{e.code} {e.read().decode('utf-8', 'replace')}")


def parse_shard(value: str) -> tuple:
    """« 2/2 » -> (1, 2) : la part de cette carte graphique et le nombre de parts."""
    match = re.fullmatch(r"(\d+)/(\d+)", value)
    if not match or not 1 <= int(match[1]) <= int(match[2]):
        raise argparse.ArgumentTypeError("attendu : I/N avec 1 <= I <= N, ex. 1/2")
    return int(match[1]) - 1, int(match[2])


def main() -> int:
    parser = argparse.ArgumentParser(description="Clonage vocal hors-ligne pour la Bible EECC TV")
    parser.add_argument("--output", default=str(ROOT / "build" / "bible_audio"), help="Dossier de sortie audio")
    parser.add_argument("--books", nargs="*", help="Limiter à certains livres (ex: Genesis John)")
    parser.add_argument("--voices", nargs="*", choices=sorted(VOICE_FILES),
                        help="Limiter à certaines voix (ex: flora ruth)")
    parser.add_argument("--dry-run", action="store_true", help="Vérifie uniquement la répartition et les fichiers")
    parser.add_argument("--upload", action="store_true", help="Envoie chaque chapitre dans le bucket bible-audio")
    parser.add_argument("--upload-only", action="store_true", help="N'envoie que les .m4a déjà générés")
    parser.add_argument("--max-hours", type=float,
                        help="Ne commence plus de chapitre qui ferait dépasser cette durée")
    parser.add_argument("--shard", type=parse_shard, default=(0, 1), metavar="I/N",
                        help="Ne fait qu'une part des chapitres (une par carte graphique), ex. 1/2")
    parser.add_argument("--prepare-only", action="store_true",
                        help="Télécharge les modèles, prépare les voix et mesure leur rythme, puis s'arrête")
    parser.add_argument("--overwrite", action="store_true",
                        help="Régénère les chapitres déjà présents (ex. après un réglage de la voix)")
    parser.add_argument("--speed", default="auto",
                        help="Vitesse de lecture : 'auto' (calée sur le débit de chaque échantillon) "
                             "ou un nombre, ex. 0.85")
    parser.add_argument("--temperature", type=float, default=0.65,
                        help="Expressivité de la voix (0.65 par défaut ; plus haut = plus d'écarts)")
    parser.add_argument("--sample", nargs=2, metavar=("LIVRE", "CHAPITRE"),
                        help="Extraits de comparaison : ce chapitre lu par les quatre voix")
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

    tts = speakers = engine = None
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
        engine = VoiceEngine(tts, speakers, out_root, args.speed, args.temperature, ffmpeg_bin)

    if args.prepare_only:
        if not engine:
            parser.error("--prepare-only ne va pas avec --upload-only")
        engine._listener()
        for voice_id in speakers:
            engine.pace_for(voice_id)
        print("Préparation terminée.")
        return 0

    logged = 0

    def render(voice_id: str, title: str, body: str, out_path: Path) -> None:
        nonlocal logged
        wav_tmp = out_root / "_tmp" / f"{out_path.stem}_{voice_id}_{args.shard[0]}.raw.wav"
        wav_tmp.parent.mkdir(parents=True, exist_ok=True)
        tempo = engine.synthesize_chapter(voice_id, title, body, wav_tmp)
        encode_chapter(wav_tmp, out_path, ffmpeg_bin, tempo, voice_id)
        wav_tmp.unlink(missing_ok=True)
        # Noté chapitre par chapitre : une coupure de Colab ne fait pas perdre la liste.
        with open(out_root / "_a_reecouter.txt", "a", encoding="utf-8") as log:
            for voice, text, score in engine.doubtful[logged:]:
                log.write(f"{voice}\t{score}\t{out_path.parent.name} {out_path.stem}\t{text}\n")
        logged = len(engine.doubtful)

    def report() -> None:
        if not engine:
            return
        print(f"[contrôle] {engine.retries} phrase(s) refaite(s), "
              f"{len(engine.doubtful)} encore imparfaite(s).")
        for voice_id, text, score in engine.doubtful:
            print(f"  à réécouter ({VOICE_NAMES[voice_id]}, {score}) : {text[:70]}")

    if args.sample:
        book_key, chapter = args.sample
        french = next(e["french_name"] for e in voice_map["books"] if e["book_key"] == book_key)
        title, body = chapter_title_and_body(french, chapter, books_obj[book_key][chapter])
        for voice_id, name in VOICE_NAMES.items():
            if args.voices and voice_id not in args.voices:
                continue
            print(f"[{name}] extrait {book_key} {chapter}")
            render(voice_id, title, body, out_root / "echantillons" / f"{name}.{CHAPTER_EXTENSION}")
        report()
        return 0

    shard_index, shard_count = args.shard
    started = time.monotonic()
    spent_seconds = spent_chars = 0
    done = uploaded = failed = failed_in_a_row = remaining = 0
    position = -1
    out_of_time = False
    for entry in voice_map["books"]:
        book_key = entry["book_key"]
        if args.books and book_key not in args.books:
            continue
        voice_id = entry["voice_id"]
        if args.voices and voice_id not in args.voices:
            continue
        chapters = books_obj.get(book_key, {})

        for ch_num, verses in sorted(chapters.items(), key=lambda kv: int(kv[0])):
            position += 1
            if position % shard_count != shard_index:
                continue
            out_path = out_root / voice_id / book_key / f"{ch_num}.{CHAPTER_EXTENSION}"

            if args.overwrite and not args.upload_only and out_path.exists():
                out_path.unlink()

            if not out_path.exists():
                if args.upload_only:
                    continue
                title, body = chapter_title_and_body(entry["french_name"], ch_num, verses)
                if args.max_hours and not out_of_time:
                    # Durée prévue d'après les chapitres déjà faits, avec une marge.
                    expected = len(body) * spent_seconds / spent_chars * 1.3 if spent_chars else 0
                    out_of_time = time.monotonic() - started + expected >= args.max_hours * 3600
                if out_of_time:
                    remaining += 1
                    continue
                print(f"[{entry['voice_name']}] {book_key} {ch_num} -> {out_path.name}")
                before = time.monotonic()
                try:
                    render(voice_id, title, body, out_path)
                except Exception as error:  # un chapitre raté n'arrête pas des heures de travail
                    failed += 1
                    failed_in_a_row += 1
                    print(f"[ERREUR] {book_key} {ch_num} : {error}", file=sys.stderr)
                    if failed_in_a_row >= 3:
                        raise
                    logged = len(engine.doubtful)  # ne pas les attribuer au chapitre suivant
                    continue
                failed_in_a_row = 0
                took = time.monotonic() - before
                spent_seconds += took
                spent_chars += len(body)
                done += 1
                print(f"  fait en {took / 60:.1f} min")

            if uploader and not uploader.exists(voice_id, book_key, ch_num):
                uploader.upload(out_path, voice_id, book_key, ch_num)
                uploaded += 1
                print(f"  envoyé : {voice_id}/{book_key}/{out_path.name}")

    report()
    if spent_seconds:
        print(f"Vitesse : {spent_chars / spent_seconds * 60:.0f} caractères par minute.")
    if out_of_time:
        print(f"Limite de temps atteinte : {remaining} chapitre(s) restent à faire.")
    print(f"Terminé : {done} chapitre(s) générés, {uploaded} envoyé(s), {failed} en erreur.")
    return 1 if failed else 0


if __name__ == "__main__":
    raise SystemExit(main())
