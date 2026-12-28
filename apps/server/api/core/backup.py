"""Copies de la base et des réglages, vérifiées, chiffrées par la passerelle Rust."""
import os
import sqlite3
import subprocess
import tempfile
import zipfile
from datetime import datetime
from pathlib import Path

from django.conf import settings

from core import config

KEEP = 48


def folder() -> Path:
    fallback = config.data_dir() / "backups"
    chosen = Path(settings.CONF.get("backup_dir") or fallback)
    try:
        chosen.mkdir(parents=True, exist_ok=True)
        return chosen
    except OSError:
        # Disque débranché : la copie reste sur le disque du système plutôt que de manquer.
        return fallback


def passphrase() -> str:
    try:
        return (config.data_dir() / "backup.pass").read_text(encoding="utf-8").strip()
    except OSError:
        return ""


def gateway_exe() -> Path | None:
    for candidate in (config.SERVER_DIR / "eecc-gateway.exe",
                      config.SERVER_DIR / "gateway" / "target" / "release" / "eecc-gateway.exe"):
        if candidate.is_file():
            return candidate
    return None


def seal(command: str, source: Path, target: Path, phrase: str) -> None:
    exe = gateway_exe()
    if exe is None:
        raise RuntimeError("eecc-gateway.exe introuvable : impossible de chiffrer ou déchiffrer.")
    # La phrase passe par l'environnement, jamais par la ligne de commande (visible de tous).
    subprocess.run([str(exe), command, str(source), str(target)], check=True, capture_output=True,
                   env={**os.environ, "EECC_PASSPHRASE": phrase})


def create(prefix: str = "eecc", keep: int = KEEP) -> Path:
    folder().mkdir(parents=True, exist_ok=True)
    stamp = datetime.now().strftime("%Y%m%d-%H%M%S-%f")[:-3]
    database = Path(settings.DATABASES["default"]["NAME"])
    with tempfile.TemporaryDirectory(dir=folder()) as temporary:
        copy = Path(temporary) / "eecc.sqlite3"
        source = sqlite3.connect(database)
        target = sqlite3.connect(copy)
        try:
            source.backup(target)
            if target.execute("PRAGMA integrity_check").fetchone()[0] != "ok":
                raise RuntimeError("La copie de la base est abîmée : rien n'a été enregistré.")
        finally:
            source.close()
            target.close()
        archive = Path(temporary) / "copie.zip"
        with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as out:
            out.write(copy, "eecc.sqlite3")
            for name in ("config.json", "partners.json"):
                if (config.data_dir() / name).is_file():
                    out.write(config.data_dir() / name, name)
        phrase = passphrase()
        if phrase and gateway_exe():
            final = folder() / f"{prefix}-{stamp}.eecc"
            seal("seal", archive, final, phrase)
        else:
            final = folder() / f"{prefix}-{stamp}.zip"
            os.replace(archive, final)
    # Chaque sorte de copie a son propre compte : les unes ne chassent pas les autres.
    same = sorted(folder().glob(prefix + "-*"), key=lambda f: f.name, reverse=True)
    for old in same[keep:]:
        old.unlink(missing_ok=True)
    return final


def listing() -> list:
    if not folder().is_dir():
        return []
    files = sorted((f for f in folder().iterdir() if f.suffix in (".eecc", ".zip")),
                   key=lambda f: (f.stat().st_mtime, f.name), reverse=True)
    return [{"name": f.name, "size_bytes": f.stat().st_size, "encrypted": f.suffix == ".eecc",
             "created_at": datetime.fromtimestamp(f.stat().st_mtime).astimezone().isoformat()} for f in files]


def restore(path: Path, phrase: str) -> None:
    """Remet la base et les réglages d'une copie. Le serveur doit être arrêté."""
    database = Path(settings.DATABASES["default"]["NAME"])
    with tempfile.TemporaryDirectory() as temporary:
        archive = path
        if path.suffix == ".eecc":
            archive = Path(temporary) / "copie.zip"
            seal("open", path, archive, phrase)
        with zipfile.ZipFile(archive) as content:
            names = set(content.namelist()) & {"eecc.sqlite3", "config.json", "partners.json"}
            if "eecc.sqlite3" not in names:
                raise RuntimeError("Cette copie ne contient pas de base.")
            for name in names:
                content.extract(name, temporary)
        check = sqlite3.connect(Path(temporary) / "eecc.sqlite3")
        try:
            if check.execute("PRAGMA integrity_check").fetchone()[0] != "ok":
                raise RuntimeError("La base de cette copie est abîmée.")
            live = sqlite3.connect(database)
            try:
                check.backup(live)
            finally:
                live.close()
        finally:
            check.close()
        for name in names - {"eecc.sqlite3"}:
            os.replace(Path(temporary) / name, config.data_dir() / name)
