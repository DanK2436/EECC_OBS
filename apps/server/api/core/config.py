"""Réglages du serveur : un seul fichier, data/config.json, lu aussi par la passerelle Rust.

Il contient les clés tirées au hasard à l'installation. Il n'est jamais dans le dépôt.
"""
import json
import os
import secrets
import shutil
from pathlib import Path

SERVER_DIR = Path(__file__).resolve().parents[2]


def data_dir() -> Path:
    return Path(os.environ.get("EECC_DATA") or SERVER_DIR / "data")


def read_json(path: Path, default=None):
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return default


def write_json(path: Path, value) -> None:
    """Écriture d'un seul coup : jamais un fichier à moitié écrit."""
    path.parent.mkdir(parents=True, exist_ok=True)
    fresh = path.with_name(path.name + ".new")
    fresh.write_text(json.dumps(value, indent=2, ensure_ascii=False), encoding="utf-8")
    os.replace(fresh, path)


DEFAULT_RENDITIONS = [
    {"name": "720p", "width": 1280, "height": 720, "video_kbps": 2500, "audio_kbps": 128},
    {"name": "480p", "width": 854, "height": 480, "video_kbps": 1000, "audio_kbps": 96},
    {"name": "360p", "width": 640, "height": 360, "video_kbps": 600, "audio_kbps": 64},
]


def defaults() -> dict:
    data = data_dir()
    return {
        "secret_key": secrets.token_urlsafe(48),
        "jwt_secret": secrets.token_urlsafe(48),
        "anon_key": "eecc_public_" + secrets.token_urlsafe(32),
        "service_key": "eecc_secret_" + secrets.token_urlsafe(48),
        "internal_secret": secrets.token_urlsafe(32),
        "studio_secret_sha256": "",
        "public_url": "http://127.0.0.1:8080",
        "bind": "0.0.0.0",
        "http_port": 8080,
        "https_port": 0,
        "tls_cert": "",
        "tls_key": "",
        "tls_password": "",
        "django_port": 8090,
        "internal_port": 8091,
        "ffmpeg": shutil.which("ffmpeg") or "ffmpeg",
        "renditions": DEFAULT_RENDITIONS,
        "segment_seconds": 2,
        "live_idle_seconds": 120,
        "auto_publish_replay": True,
        "files_dir": str(data / "files"),
        "live_dir": str(data / "live"),
        "archive_dir": str(data / "archive"),
        # Dossiers de directs sur d'autres disques, utilisés quand le premier est plein.
        "extra_archive_dirs": [],
        "backup_dir": str(data / "backups"),
        "console_dir": str(SERVER_DIR / "console"),
        "legacy_supabase_url": "",
        "legacy_supabase_key": "",
    }


def load(create: bool = False) -> dict:
    path = data_dir() / "config.json"
    saved = read_json(path)
    if saved is None:
        if not create:
            raise SystemExit(f"Serveur pas encore installé : lancez « manage.py eecc setup » ({path}).")
        saved = {}
    # Une mise à jour ajoute les réglages nouveaux sans jamais changer les clés.
    full = {**defaults(), **saved}
    if full != saved:
        write_json(path, full)
    return full


def archive_dirs(conf: dict) -> list:
    """Le dossier principal des directs, puis ceux des autres disques."""
    found = [Path(p) for p in [conf["archive_dir"], *conf.get("extra_archive_dirs", [])] if p]
    # Le dossier de secours (disque du système) ne compte que s'il a servi.
    spare = data_dir() / "archive"
    if spare.is_dir():
        found.append(spare)
    return list(dict.fromkeys(found))


def partners() -> dict:
    """Clés des services extérieurs (Brevo, MaishaPay) et rediffusions : data/partners.json."""
    return read_json(data_dir() / "partners.json", {}) or {}


def save_partners(value: dict) -> None:
    write_json(data_dir() / "partners.json", value)
