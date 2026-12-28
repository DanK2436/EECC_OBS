"""Lance le serveur EECC, relance ce qui s'arrête et fait la copie de chaque heure.

C'est le seul programme que Windows démarre : l'API (Django) et la passerelle (Rust) sont les
siens et s'arrêtent avec lui.
"""
import argparse
import ctypes
import os
import subprocess
import sys
import threading
import time
import traceback
from ctypes import wintypes
from datetime import datetime
from pathlib import Path

APP = Path(__file__).resolve().parent
LOG_LIMIT = 10 * 1024 * 1024
FIRST_BACKUP, BACKUP_EVERY = 300, 3600
HIDDEN = 0x08000000  # CREATE_NO_WINDOW


def console_python() -> str:
    # « pythonw » n'écrit nulle part : les programmes lancés ont besoin de l'autre.
    found = Path(sys.executable).with_name("python.exe")
    return str(found if found.is_file() else sys.executable)


def gather_children():
    """Un « travail » Windows : quand le superviseur disparaît, Windows arrête ses programmes."""
    class Basic(ctypes.Structure):
        _fields_ = [("process_time", ctypes.c_int64), ("job_time", ctypes.c_int64), ("flags", wintypes.DWORD),
                    ("minimum", ctypes.c_size_t), ("maximum", ctypes.c_size_t), ("active", wintypes.DWORD),
                    ("affinity", ctypes.c_size_t), ("priority", wintypes.DWORD), ("scheduling", wintypes.DWORD)]

    class Extended(ctypes.Structure):
        _fields_ = [("basic", Basic), ("io", ctypes.c_uint64 * 6), ("process_memory", ctypes.c_size_t),
                    ("job_memory", ctypes.c_size_t), ("peak_process", ctypes.c_size_t), ("peak_job", ctypes.c_size_t)]

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateJobObjectW.restype = wintypes.HANDLE
    kernel.SetInformationJobObject.argtypes = [wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD]
    kernel.AssignProcessToJobObject.argtypes = [wintypes.HANDLE, wintypes.HANDLE]
    job = kernel.CreateJobObjectW(None, None)
    limits = Extended()
    limits.basic.flags = 0x2000  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
    kernel.SetInformationJobObject(job, 9, ctypes.byref(limits), ctypes.sizeof(limits))
    return lambda process: kernel.AssignProcessToJobObject(job, int(process._handle))


class Keeper:
    def __init__(self, data: Path):
        self.data = data
        self.logs = data / "logs"
        self.logs.mkdir(parents=True, exist_ok=True)
        self.env = {**os.environ, "EECC_DATA": str(data), "PYTHONUTF8": "1"}
        self.adopt = gather_children() if os.name == "nt" else (lambda process: None)

    def note(self, text: str) -> None:
        with open(self.log("superviseur"), "a", encoding="utf-8") as out:
            out.write(f"{datetime.now():%Y-%m-%d %H:%M:%S} {text}\n")

    def log(self, name: str) -> Path:
        path = self.logs / f"{name}.log"
        try:
            if path.stat().st_size > LOG_LIMIT:
                os.replace(path, path.with_suffix(".log.1"))
        except OSError:
            pass
        return path

    def start(self, name: str, command: list) -> subprocess.Popen:
        process = subprocess.Popen(command, env=self.env, cwd=APP, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                   stdin=subprocess.DEVNULL, creationflags=HIDDEN if os.name == "nt" else 0)
        self.adopt(process)
        threading.Thread(target=self.collect, args=(name, process.stdout), daemon=True).start()
        return process

    def collect(self, name: str, stream) -> None:
        """Recopie ce qu'un programme affiche dans son journal, qui reste borné même après des mois."""
        for line in iter(stream.readline, b""):
            try:
                with open(self.log(name), "ab") as out:
                    out.write(line)
            except OSError:
                pass  # disque plein : le programme continue, sa sortie est perdue


def commands() -> dict:
    # Le Python livré ignore les variables PYTHON* : l'UTF-8 se demande ici.
    manage = [console_python(), "-X", "utf8", "-u", str(APP / "api" / "manage.py"), "eecc"]
    gateway = APP / "eecc-gateway.exe"
    return {"api": [*manage, "serve"], "passerelle": [str(gateway)], "copie": [*manage, "backup"]}


def keep(keeper: Keeper) -> None:
    known = commands()
    running: dict = {}
    started: dict = {}
    failures = {"api": 0, "passerelle": 0}
    wait_until = {"api": 0.0, "passerelle": 0.0}
    next_backup = time.monotonic() + FIRST_BACKUP
    copy = None
    keeper.note("démarrage")
    request = keeper.data / "restart.request"
    request.unlink(missing_ok=True)
    while True:
        now = time.monotonic()
        # Un réglage changé dans la console : on relance le programme concerné.
        if request.is_file():
            wanted = request.read_text(encoding="utf-8", errors="replace").strip()
            request.unlink(missing_ok=True)
            time.sleep(1)  # la réponse à la console part d'abord
            for name, process in list(running.items()):
                if wanted in (name, "tout"):
                    keeper.note(f"{name} : relance demandée")
                    process.terminate()
                    process.wait(timeout=20)
                    del running[name]
                    failures[name] = 0
        for name in failures:
            process = running.get(name)
            if process is not None and process.poll() is not None:
                # Un programme qui a tenu une minute repart tout de suite ; sinon on espace.
                failures[name] = 0 if now - started[name] > 60 else failures[name] + 1
                wait_until[name] = now + (1, 2, 5, 10, 30)[min(failures[name], 4)]
                keeper.note(f"{name} : arrêt (code {process.returncode}), relance")
                del running[name]
                process = None
            if process is None and now >= wait_until[name]:
                try:
                    running[name], started[name] = keeper.start(name, known[name]), now
                except OSError as error:
                    keeper.note(f"{name} : impossible à lancer ({error})")
                    wait_until[name] = now + 30
        if copy is not None and copy.poll() is not None:
            if copy.returncode:
                keeper.note(f"copie : échec (code {copy.returncode}), voir copie.log")
            copy = None
        if copy is None and now >= next_backup:
            copy, next_backup = keeper.start("copie", known["copie"]), now + BACKUP_EVERY
        time.sleep(1)


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--data", required=True)
    keeper = Keeper(Path(parser.parse_args().data))
    try:
        keep(keeper)
    except Exception:
        # Sous le planificateur rien ne s'affiche : la cause doit rester quelque part.
        keeper.note(traceback.format_exc())
        raise


if __name__ == "__main__":
    main()
