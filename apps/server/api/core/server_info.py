"""L'adresse du serveur, ses disques, et ce que les applications lisent pour s'y brancher."""
import ctypes
import hashlib
import os
import shutil
import socket
import string
from pathlib import Path
from urllib.parse import urlsplit

from django.conf import settings

from core import config
from core.policies import TABLES
from core.triggers import live_now
from core.web import ApiError, reply


def fail(message: str, status: int = 400) -> ApiError:
    return ApiError(status, {"error": message, "error_code": "server"})


def save(**changes) -> None:
    path = config.data_dir() / "config.json"
    conf = config.read_json(path, {}) or {}
    conf.update(changes)
    settings.CONF.update(changes)
    config.write_json(path, conf)


def request_restart(what: str = "passerelle") -> None:
    """Le superviseur lit ce fichier et relance le programme demandé."""
    config.data_dir().mkdir(parents=True, exist_ok=True)
    (config.data_dir() / "restart.request").write_text(what, encoding="utf-8")


def refuse_during_live() -> None:
    if live_now():
        raise fail("Un direct est en cours : faites ce changement après.", 409)


def public(request):
    """Ouvert à tous : de quoi brancher une application à partir de la seule adresse.
    La clé rendue est la clé publique, déjà présente dans chaque application."""
    return reply({"name": "EECC", "url": settings.CONF["public_url"], "anon_key": settings.CONF["anon_key"]})


# --- Adresse ------------------------------------------------------------------------------
def addresses() -> list:
    """Les adresses de ce PC sur le réseau local, prêtes à saisir dans les applications."""
    found = []
    try:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as probe:
            probe.connect(("192.0.2.1", 9))  # aucune donnée n'est envoyée
            found.append(probe.getsockname()[0])
    except OSError:
        pass
    try:
        found += [info[4][0] for info in socket.getaddrinfo(socket.gethostname(), None, socket.AF_INET)]
    except OSError:
        pass
    port = settings.CONF["http_port"]
    suffix = "" if port == 80 else f":{port}"
    return [f"http://{ip}{suffix}" for ip in dict.fromkeys(found)
            if not ip.startswith(("127.", "169.254.", "0."))]


def check_address(text: str) -> str:
    try:
        parts = urlsplit(str(text or "").strip().rstrip("/"))
        parts.port  # lève une erreur si le port n'est pas un nombre valable
    except ValueError as error:
        raise fail("Adresse illisible.") from error
    if (parts.scheme not in ("http", "https") or not parts.hostname or parts.path or parts.query
            or parts.fragment or parts.username or any(c in parts.netloc for c in " \"'<>\\")):
        raise fail("Adresse attendue : http://192.168.1.20 ou https://api.mon-eglise.org")
    return f"{parts.scheme}://{parts.netloc}"


def move_addresses(old: str, new: str) -> int:
    """Les liens enregistrés pointent désormais vers la nouvelle adresse."""
    old, new = old.rstrip("/") + "/", new.rstrip("/") + "/"
    changed = 0
    for table in TABLES.values():
        model = table.model
        texts = [f.attname for f in model._meta.concrete_fields if f.get_internal_type() in ("TextField", "CharField")
                 and not f.primary_key]
        if not texts:
            continue
        for row in model.objects.all().iterator():
            updates = {f: getattr(row, f).replace(old, new) for f in texts
                       if isinstance(getattr(row, f), str) and old in getattr(row, f)}
            if updates:
                model.objects.filter(pk=row.pk).update(**updates)
                changed += 1
    return changed


def set_address(text: str) -> int:
    new = check_address(text)
    old = settings.CONF["public_url"].rstrip("/")
    if new == old:
        return 0
    changed = move_addresses(old, new)
    save(public_url=new)
    return changed


def set_studio_secret(secret: str) -> None:
    secret = str(secret or "").strip()
    if len(secret) < 16 or len(secret) > 200:
        raise fail("Le code de la régie compte au moins 16 caractères.")
    save(studio_secret_sha256=hashlib.sha256(secret.encode()).hexdigest())
    request_restart()


def set_backup_phrase(phrase: str) -> None:
    phrase = str(phrase or "").strip()
    if len(phrase) < 12 or len(phrase) > 200:
        raise fail("La phrase des copies compte au moins 12 caractères.")
    (config.data_dir() / "backup.pass").write_text(phrase, encoding="utf-8")


# --- Disques ------------------------------------------------------------------------------
def _label(root: str) -> str:
    if os.name != "nt":
        return ""
    name = ctypes.create_unicode_buffer(261)
    ok = ctypes.windll.kernel32.GetVolumeInformationW(root, name, len(name), None, None, None, None, 0)
    return name.value if ok else ""


def drives() -> list:
    roots = [f"{letter}:\\" for letter in string.ascii_uppercase] if os.name == "nt" else ["/"]
    found = []
    for root in roots:
        try:
            usage = shutil.disk_usage(root)
        except OSError:
            continue
        found.append({"root": root, "label": _label(root), "total_bytes": usage.total, "free_bytes": usage.free})
    return found


def folder_state(path: Path) -> dict:
    state = {"path": str(path), "available": not path.anchor or Path(path.anchor).exists(),
             "total_bytes": None, "free_bytes": None}
    if state["available"]:
        probe = path
        while not probe.exists() and probe != probe.parent:
            probe = probe.parent
        try:
            usage = shutil.disk_usage(probe)
            state["total_bytes"], state["free_bytes"] = usage.total, usage.free
        except OSError:
            state["available"] = False
    return state


def storage() -> dict:
    conf = settings.CONF
    return {"drives": drives(), "files": folder_state(Path(conf["files_dir"])),
            "archives": [folder_state(p) for p in config.archive_dirs(conf)],
            "backups": folder_state(Path(conf["backup_dir"]))}


def add_archive(text: str) -> None:
    refuse_during_live()
    path = Path(str(text or "").strip().strip('"'))
    if not path.is_absolute() or str(path) == path.anchor:
        raise fail("Indiquez un dossier complet sur un disque, par exemple E:\\EECC\\directs")
    if any(os.path.normcase(str(p)) == os.path.normcase(str(path)) for p in config.archive_dirs(settings.CONF)):
        raise fail("Ce dossier est déjà utilisé.", 409)
    try:
        path.mkdir(parents=True, exist_ok=True)
        probe = path / ".eecc-essai"
        probe.write_bytes(b"ok")
        probe.unlink()
    except OSError as error:
        raise fail("Impossible d'écrire dans ce dossier.") from error
    save(extra_archive_dirs=[*settings.CONF.get("extra_archive_dirs", []), str(path)])
    request_restart()


def remove_archive(text: str) -> None:
    refuse_during_live()
    extras = settings.CONF.get("extra_archive_dirs", [])
    if text not in extras:
        raise fail("Ce dossier n'est pas dans la liste.", 404)
    path = Path(text)
    if path.is_dir() and any((d / "session.json").is_file() for d in path.iterdir()):
        raise fail("Ce dossier contient des directs : supprimez-les d'abord, ou gardez-le dans la liste.", 409)
    save(extra_archive_dirs=[p for p in extras if p != text])
    request_restart()
