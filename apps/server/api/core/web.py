"""Ce qui est commun à toutes les demandes : qui parle, erreurs, réponses, limites."""
import hashlib
import hmac
import json
import logging
import threading
import time
import uuid
from datetime import date, datetime
from decimal import Decimal
from functools import cached_property

from django.conf import settings
from django.db import DatabaseError, IntegrityError
from django.http import HttpResponse

from core import tokens

log = logging.getLogger("eecc")


class ApiError(Exception):
    def __init__(self, status: int, body: dict):
        super().__init__(body.get("message") or body.get("msg") or body.get("error") or "")
        self.status = status
        self.body = body


def rest_error(status: int, code: str, message: str, details: str | None = None) -> ApiError:
    return ApiError(status, {"code": code, "message": message, "details": details, "hint": None})


def auth_error(status: int, code: str, message: str) -> ApiError:
    return ApiError(status, {"code": status, "error_code": code, "msg": message})


def json_default(value):
    if isinstance(value, datetime):
        return value.isoformat()
    if isinstance(value, date):
        return value.isoformat()
    if isinstance(value, Decimal):
        return float(value)
    if isinstance(value, uuid.UUID):
        return str(value)
    raise TypeError(type(value).__name__)


def reply(value, status: int = 200, headers: dict | None = None) -> HttpResponse:
    response = HttpResponse(
        json.dumps(value, default=json_default, ensure_ascii=False, separators=(",", ":")),
        status=status, content_type="application/json; charset=utf-8",
    )
    for name, content in (headers or {}).items():
        response[name] = content
    return response


def empty(status: int = 204) -> HttpResponse:
    response = HttpResponse(status=status)
    del response["Content-Type"]
    return response


def body_json(request, limit: int = 1_048_576):
    length = int(request.META.get("CONTENT_LENGTH") or 0)
    if length > limit:
        raise rest_error(413, "too_large", "Payload too large")
    raw = request.read(limit + 1)
    if len(raw) > limit:
        raise rest_error(413, "too_large", "Payload too large")
    if not raw:
        return {}
    try:
        return json.loads(raw)
    except ValueError as error:
        raise rest_error(400, "PGRST102", "Invalid JSON body") from error


def body_object(request) -> dict:
    value = body_json(request)
    # La bibliothèque Dart envoie « null » pour une procédure sans paramètre.
    if value is None:
        return {}
    if not isinstance(value, dict):
        raise rest_error(400, "PGRST102", "A JSON object is required")
    return value


def client_ip(request) -> str:
    # La passerelle écrit cette adresse elle-même et efface celle qu'on lui dicterait.
    return request.META.get("HTTP_X_FORWARDED_FOR") or request.META.get("REMOTE_ADDR") or ""


class Context:
    """Qui parle : la clé d'application suffit pour lire, un jeton dit au nom de qui."""

    def __init__(self, request, role: str, claims: dict):
        self.request = request
        self.role = role
        self.claims = claims
        self.ip = client_ip(request)

    @property
    def is_service(self) -> bool:
        return self.role == "service_role"

    @property
    def user_id(self) -> uuid.UUID | None:
        if self.role != "authenticated":
            return None
        try:
            return uuid.UUID(str(self.claims.get("sub")))
        except ValueError:
            return None

    @cached_property
    def roles(self) -> set:
        if not self.user_id:
            return set()
        from core.models import UserRole
        return set(UserRole.objects.filter(user_id=self.user_id).values_list("role", flat=True))

    def has(self, *roles: str) -> bool:
        """Comme has_role() chez Supabase : l'administrateur a tous les rôles."""
        return self.is_service or "admin" in self.roles or any(r in self.roles for r in roles)


def _same(a: str, b: str) -> bool:
    return hmac.compare_digest(a.encode(), b.encode())


def identify(request, require_key: bool = True) -> Context:
    conf = settings.CONF
    header = request.META.get("HTTP_AUTHORIZATION", "")
    bearer = header[7:].strip() if header[:7].lower() == "bearer " else ""
    key = request.META.get("HTTP_APIKEY") or request.GET.get("apikey") or bearer
    if not key:
        if require_key:
            raise rest_error(401, "no_api_key", "No API key found in request")
        return Context(request, "anon", {"role": "anon"})
    service = _same(key, conf["service_key"])
    if not service and not _same(key, conf["anon_key"]):
        # Sans en-tête apikey, le porteur est un jeton de compte.
        if key != bearer or require_key:
            raise rest_error(401, "invalid_api_key", "Invalid API key")
    if bearer and not _same(bearer, conf["anon_key"]) and not _same(bearer, conf["service_key"]):
        try:
            claims = tokens.read(conf["jwt_secret"], bearer)
        except tokens.BadToken as error:
            raise rest_error(401, "PGRST303" if error.expired else "PGRST301", str(error)) from error
        return Context(request, "authenticated", claims)
    service = service or (bool(bearer) and _same(bearer, conf["service_key"]))
    role = "service_role" if service else "anon"
    return Context(request, role, {"role": role})


def require_user(ctx: Context) -> uuid.UUID:
    if not ctx.user_id:
        raise ApiError(401, {"error": "Non autorisé", "message": "Non autorisé"})
    return ctx.user_id


def studio_secret_ok(secret) -> bool:
    expected = settings.CONF.get("studio_secret_sha256") or ""
    if not expected or not isinstance(secret, str) or len(secret) < 16:
        return False
    return _same(hashlib.sha256(secret.encode()).hexdigest(), expected)


class Throttle:
    """Compte des essais sur une fenêtre glissante (en mémoire : un seul processus)."""

    def __init__(self, limit: int, window: int):
        self.limit = limit
        self.window = window
        self._hits: dict = {}
        self._lock = threading.Lock()

    def _recent(self, key, now: float) -> list:
        hits = [t for t in self._hits.get(key, ()) if now - t < self.window]
        self._hits[key] = hits
        return hits

    def blocked(self, key) -> bool:
        with self._lock:
            return len(self._recent(key, time.monotonic())) >= self.limit

    def hit(self, key) -> None:
        with self._lock:
            now = time.monotonic()
            self._recent(key, now).append(now)
            if len(self._hits) > 20_000:
                self._hits.clear()

    def take(self, key) -> bool:
        """Vrai si l'essai est permis, et il est alors compté."""
        if self.blocked(key):
            return False
        self.hit(key)
        return True

    def clear(self) -> None:
        with self._lock:
            self._hits.clear()


def audit(actor, action: str, entity_type: str, entity_id=None, metadata: dict | None = None, ctx=None) -> None:
    from core.models import AuditLog
    AuditLog.objects.create(
        actor_id=actor, action=action, entity_type=entity_type,
        entity_id=None if entity_id is None else str(entity_id),
        metadata=json.loads(json.dumps(metadata or {}, default=json_default)),
        ip_address=ctx.ip if ctx else None,
        user_agent=ctx.request.META.get("HTTP_USER_AGENT", "")[:200] if ctx else None,
    )


class ApiMiddleware:
    def __init__(self, get_response):
        self.get_response = get_response

    def __call__(self, request):
        response = self.get_response(request)
        response["X-Content-Type-Options"] = "nosniff"
        response["Cache-Control"] = response.get("Cache-Control", "no-store")
        return response

    def process_exception(self, request, error):
        if isinstance(error, ApiError):
            return reply(error.body, error.status)
        if isinstance(error, IntegrityError):
            text = str(error)
            code = "23505" if "UNIQUE" in text else "23503" if "FOREIGN KEY" in text else "23502"
            return reply({"code": code, "message": "Constraint violation", "details": None, "hint": None}, 409)
        if isinstance(error, DatabaseError) and str(error).startswith("no such "):
            log.error("La base ne correspond plus à ce que le serveur attend : %s", error)
            return reply({"code": "PGRST205", "message": "A table or column the server needs is missing",
                          "details": None, "hint": "Restaurez une copie de la base."}, 500)
        # Une panne ne raconte pas la base à celui qui l'a provoquée.
        log.error("%s %s : %s", request.method, request.path, error, exc_info=error)
        return reply({"code": "unexpected_failure", "message": "Internal error"}, 500)
