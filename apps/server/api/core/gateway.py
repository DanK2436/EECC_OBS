"""Prévient la passerelle Rust (même PC) : messages en temps réel et morceaux du direct.

Envoi en arrière-plan et dans l'ordre : une demande n'attend jamais la passerelle.
"""
import json
import logging
import queue
import threading
import urllib.request

from django.conf import settings

from core.web import json_default

log = logging.getLogger("eecc")
_queue: queue.Queue = queue.Queue(maxsize=2000)
_started = False
_lock = threading.Lock()


def call(method: str, path: str, payload=None, timeout: float = 3.0):
    """Appel direct, avec la réponse : pour la console (bannissements, audience)."""
    request = urllib.request.Request(
        f"http://127.0.0.1:{settings.CONF['internal_port']}{path}", method=method,
        data=None if payload is None else json.dumps(payload, default=json_default).encode(),
        headers={"x-eecc-internal": settings.CONF["internal_secret"], "Content-Type": "application/json"},
    )
    with urllib.request.urlopen(request, timeout=timeout) as response:
        return json.loads(response.read() or b"null")


def _work() -> None:
    while True:
        path, payload = _queue.get()
        try:
            call("POST", path, payload)
        except (OSError, ValueError) as error:
            log.debug("passerelle injoignable : %s", error)


def send(path: str, payload) -> None:
    global _started
    with _lock:
        if not _started:
            threading.Thread(target=_work, daemon=True, name="passerelle").start()
            _started = True
    try:
        _queue.put_nowait((path, payload))
    except queue.Full:
        log.warning("file vers la passerelle pleine : message perdu")
