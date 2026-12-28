"""Jetons signés (JWT HS256), avec la seule bibliothèque standard."""
import base64
import hashlib
import hmac
import json
import time


class BadToken(Exception):
    def __init__(self, expired: bool = False):
        super().__init__("JWT expired" if expired else "JWT invalid")
        self.expired = expired


def _b64(data: bytes) -> str:
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode("ascii")


def _unb64(text: str) -> bytes:
    return base64.urlsafe_b64decode(text + "=" * (-len(text) % 4))


_HEADER = _b64(b'{"alg":"HS256","typ":"JWT"}')


def sign(secret: str, claims: dict) -> str:
    body = f"{_HEADER}.{_b64(json.dumps(claims, separators=(',', ':')).encode())}"
    return f"{body}.{_b64(hmac.new(secret.encode(), body.encode(), hashlib.sha256).digest())}"


def read(secret: str, token: str, now: float | None = None) -> dict:
    parts = token.split(".")
    if len(parts) != 3:
        raise BadToken()
    # La signature d'abord ; l'algorithme est toujours le nôtre, quoi que dise l'en-tête.
    expected = hmac.new(secret.encode(), f"{parts[0]}.{parts[1]}".encode(), hashlib.sha256).digest()
    try:
        if not hmac.compare_digest(_unb64(parts[2]), expected):
            raise BadToken()
        claims = json.loads(_unb64(parts[1]))
    except (ValueError, UnicodeDecodeError) as error:
        raise BadToken() from error
    if not isinstance(claims, dict) or not isinstance(claims.get("exp"), (int, float)):
        raise BadToken()
    if claims["exp"] <= (now if now is not None else time.time()):
        raise BadToken(expired=True)
    return claims
