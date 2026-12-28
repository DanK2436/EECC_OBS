"""Connexion des comptes, comme /auth/v1 chez Supabase (ce dont les applications se servent)."""
import hashlib
import hmac
import json
import re
import secrets
import time
import urllib.request
from datetime import timedelta

from django.conf import settings
from django.contrib.auth.hashers import check_password, make_password
from django.db import transaction
from django.utils import timezone

from core import tokens
from core.models import AuthRefreshToken, AuthSession, AuthUser, Profile, UserRole
from core.web import Throttle, auth_error, audit, body_object, empty, identify, reply

ACCESS_SECONDS = 3600
# Deux demandes du même renouvellement, à quelques secondes d'écart : le téléphone a perdu
# la réponse. Au-delà, c'est un jeton volé qui ressert, et la session est fermée.
REUSE_GRACE_SECONDS = 60
EMAIL = re.compile(r"^[^@\s]{1,64}@[^@\s]{1,190}\.[^@\s]{2,24}$")

by_account = Throttle(8, 900)
by_address = Throttle(40, 900)
signups = Throttle(30, 3600)


def user_json(user: AuthUser) -> dict:
    created = user.created_at.isoformat()
    return {
        "id": str(user.id),
        "aud": "authenticated",
        "role": "authenticated",
        "email": user.email,
        "email_confirmed_at": created,
        "confirmed_at": created,
        "phone": "",
        "last_sign_in_at": user.last_sign_in_at.isoformat() if user.last_sign_in_at else None,
        "app_metadata": {"provider": "email", "providers": ["email"]},
        "user_metadata": user.user_metadata or {},
        "identities": [],
        "created_at": created,
        "updated_at": user.updated_at.isoformat(),
        "is_anonymous": False,
    }


def _hash(token: str) -> str:
    return hashlib.sha256(token.encode()).hexdigest()


def session_json(session: AuthSession, refresh_token: str) -> dict:
    user = session.user
    now = int(time.time())
    access = tokens.sign(settings.CONF["jwt_secret"], {
        "iss": settings.CONF["public_url"] + "/auth/v1",
        "sub": str(user.id),
        "aud": "authenticated",
        "role": "authenticated",
        "email": user.email,
        "iat": now,
        "exp": now + ACCESS_SECONDS,
        "session_id": str(session.id),
        "aal": session.aal,
        "user_metadata": user.user_metadata or {},
        "app_metadata": {"provider": "email"},
    })
    return {
        "access_token": access,
        "token_type": "bearer",
        "expires_in": ACCESS_SECONDS,
        "expires_at": now + ACCESS_SECONDS,
        "refresh_token": refresh_token,
        "user": user_json(user),
    }


def open_session(user: AuthUser, ctx, aal: str = "aal1") -> dict:
    session = AuthSession.objects.create(
        user=user, aal=aal, ip=ctx.ip[:64], user_agent=ctx.request.META.get("HTTP_USER_AGENT", "")[:200])
    token = secrets.token_urlsafe(32)
    AuthRefreshToken.objects.create(token_hash=_hash(token), session=session)
    user.last_sign_in_at = timezone.now()
    user.save(update_fields=["last_sign_in_at"])
    return session_json(session, token)


def create_user(email: str, password: str, metadata: dict, *, role: str = "fidele") -> AuthUser:
    email = email.strip().lower()
    with transaction.atomic():
        user = AuthUser.objects.create(email=email, password=make_password(password), user_metadata=metadata)
        Profile.objects.update_or_create(id=user.id, defaults={
            "email": email,
            "display_name": str(metadata.get("display_name") or email.split("@")[0])[:120],
            "phone": str(metadata["phone"])[:40] if metadata.get("phone") else None,
        })
        UserRole.objects.get_or_create(user_id=user.id, role=role)
    return user


def _legacy_password(email: str, password: str) -> bool:
    """Compte repris de Supabase : l'ancien service confirme le mot de passe une dernière fois."""
    conf = settings.CONF
    url, key = conf.get("legacy_supabase_url"), conf.get("legacy_supabase_key")
    if not url or not key or not url.startswith("https://"):
        return False
    request = urllib.request.Request(
        url.rstrip("/") + "/auth/v1/token?grant_type=password",
        data=json.dumps({"email": email, "password": password}).encode(),
        headers={"apikey": key, "Content-Type": "application/json", "User-Agent": "eecc-server"},
    )
    try:
        with urllib.request.urlopen(request, timeout=10) as response:
            return response.status == 200
    except OSError:
        return False


def check_credentials(email: str, password: str, ctx) -> AuthUser:
    email = email.strip().lower()
    if by_account.blocked((email, ctx.ip)) or by_address.blocked(ctx.ip):
        raise auth_error(429, "over_request_rate_limit", "Trop d'essais. Réessayez dans quelques minutes.")
    user = AuthUser.objects.filter(email=email).first()
    good = False
    if user and user.password:
        good = check_password(password, user.password)
    elif user and user.legacy and _legacy_password(email, password):
        user.password = make_password(password)
        user.legacy = False
        user.save(update_fields=["password", "legacy"])
        good = True
    else:
        # Le même temps de calcul : la réponse ne dit pas si le compte existe.
        make_password(password)
    if not good:
        by_account.hit((email, ctx.ip))
        by_address.hit(ctx.ip)
        raise auth_error(400, "invalid_credentials", "Invalid login credentials")
    if user.banned:
        raise auth_error(400, "user_banned", "User is banned")
    return user


def _child(token: str) -> str:
    """Le jeton suivant se recalcule : un téléphone qui a perdu la réponse retrouve le même."""
    digest = hmac.new(settings.CONF["jwt_secret"].encode(), b"refresh:" + token.encode(), hashlib.sha256).hexdigest()
    return digest[:48]


def refresh(token: str, ctx) -> dict:
    with transaction.atomic():
        found = AuthRefreshToken.objects.select_related("session__user").filter(token_hash=_hash(token)).first()
        if not found:
            raise auth_error(400, "refresh_token_not_found", "Invalid Refresh Token: Refresh Token Not Found")
        session = found.session
        if session.user.banned:
            raise auth_error(400, "user_banned", "User is banned")
        following = _child(token)
        now = timezone.now()
        if found.used_at is None:
            found.used_at = now
            found.save(update_fields=["used_at"])
            AuthRefreshToken.objects.get_or_create(token_hash=_hash(following), defaults={"session": session})
        if now - found.used_at <= timedelta(seconds=REUSE_GRACE_SECONDS):
            session.refreshed_at = now
            session.save(update_fields=["refreshed_at"])
            return session_json(session, following)
    # Hors de la transaction : la fermeture de la session doit rester, malgré le refus.
    AuthSession.objects.filter(id=session.id).delete()
    raise auth_error(400, "refresh_token_already_used", "Invalid Refresh Token: Already Used")


def _current_user(ctx) -> AuthUser:
    user = AuthUser.objects.filter(id=ctx.user_id).first() if ctx.user_id else None
    if not user or user.banned or not AuthSession.objects.filter(id=ctx.claims.get("session_id"), user=user).exists():
        raise auth_error(401, "session_not_found", "Session not found")
    return user


def view(request, path: str):
    if path == "health":
        return reply({"name": "eecc-auth", "version": "1"})
    ctx = identify(request)
    route = (request.method, path)

    if route == ("POST", "signup"):
        body = body_object(request)
        email, password = str(body.get("email") or "").strip().lower(), str(body.get("password") or "")
        if not EMAIL.match(email):
            raise auth_error(400, "validation_failed", "Unable to validate email address: invalid format")
        if len(password) < 6 or len(password) > 256:
            raise auth_error(422, "weak_password", "Password should be at least 6 characters.")
        if not signups.take(ctx.ip):
            raise auth_error(429, "over_request_rate_limit", "Trop d'inscriptions depuis ce réseau.")
        if AuthUser.objects.filter(email=email).exists():
            raise auth_error(422, "user_already_exists", "User already registered")
        metadata = body.get("data") if isinstance(body.get("data"), dict) else {}
        user = create_user(email, password, metadata)
        return reply(open_session(user, ctx))

    if route == ("POST", "token"):
        body = body_object(request)
        grant = request.GET.get("grant_type")
        if grant == "password":
            user = check_credentials(str(body.get("email") or ""), str(body.get("password") or ""), ctx)
            return reply(open_session(user, ctx))
        if grant == "refresh_token":
            return reply(refresh(str(body.get("refresh_token") or ""), ctx))
        raise auth_error(400, "validation_failed", "unsupported_grant_type")

    if route == ("GET", "user"):
        return reply(user_json(_current_user(ctx)))

    if route == ("PUT", "user"):
        user = _current_user(ctx)
        body = body_object(request)
        if "password" in body:
            password = str(body["password"])
            if len(password) < 6 or len(password) > 256:
                raise auth_error(422, "weak_password", "Password should be at least 6 characters.")
            user.password = make_password(password)
            # Les autres appareils sont déconnectés.
            AuthSession.objects.filter(user=user).exclude(id=ctx.claims.get("session_id")).delete()
            audit(user.id, "PASSWORD_CHANGED", "auth_users", user.id, ctx=ctx)
        if isinstance(body.get("data"), dict):
            user.user_metadata = {**(user.user_metadata or {}), **body["data"]}
        user.updated_at = timezone.now()
        user.save()
        return reply(user_json(user))

    if route == ("POST", "logout"):
        if ctx.user_id:
            scope = request.GET.get("scope", "global")
            sessions = AuthSession.objects.filter(user_id=ctx.user_id)
            current = ctx.claims.get("session_id")
            if scope == "local":
                sessions.filter(id=current).delete()
            elif scope == "others":
                sessions.exclude(id=current).delete()
            else:
                sessions.delete()
        return empty()

    raise auth_error(404, "not_found", "Not found")
