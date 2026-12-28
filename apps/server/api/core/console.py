"""/admin/v1 : ce que la console d'administration (Flutter) demande. Administrateurs
seulement, avec un code Authenticator."""
import base64
import hashlib
import hmac
import json
import secrets
import shutil
import struct
import time
import urllib.parse
import uuid
from datetime import datetime, timedelta, timezone
from pathlib import Path

from django.conf import settings
from django.contrib.auth.hashers import make_password
from django.db import transaction
from django.db.models import Count, Q, Sum

from core import auth, backup, config, dynamic, gateway, server_info, sqlconsole
from core import models as m
from core import query as q
from core.policies import TABLES
from core.rest import serialize
from core.rpc import add_replay
from core.web import ApiError, audit, body_object, client_ip, identify, reply

ROLES = ("visitor", "fidele", "editor", "producer", "treasurer", "admin")
# Les traces d'argent et le journal ne s'effacent pas depuis la console.
KEPT = {"audit_logs", "donations", "withdrawal_requests", "treasury_settings", "studio_live",
        "app_ecosystem_config", "profiles", "user_roles"}
PARTNER_KEYS = ("BREVO_API_KEY", "BREVO_SENDER_EMAIL", "BREVO_SENDER_NAME", "MAISHAPAY_PUBLIC_KEY",
                "MAISHAPAY_SECRET_KEY", "MAISHAPAY_WEBHOOK_SECRET", "MAISHAPAY_REST_URL",
                "MAISHAPAY_CHECKOUT_URL", "MAISHAPAY_API_URL")


def fail(status: int, message: str, code: str = "error") -> ApiError:
    return ApiError(status, {"error": message, "error_code": code})


# --- Authenticator (RFC 6238) -------------------------------------------------------------
def totp_code(secret: str, step: int) -> str:
    key = base64.b32decode(secret + "=" * (-len(secret) % 8))
    digest = hmac.new(key, struct.pack(">Q", step), hashlib.sha1).digest()
    offset = digest[-1] & 0x0F
    return f"{(struct.unpack('>I', digest[offset:offset + 4])[0] & 0x7FFFFFFF) % 1_000_000:06d}"


def totp_step(secret: str, code: str, after: int) -> int | None:
    """La tranche de 30 s acceptée, jamais deux fois la même."""
    now = int(time.time()) // 30
    for step in (now - 1, now, now + 1):
        if step > after and hmac.compare_digest(totp_code(secret, step), code):
            return step
    return None


def _local(ip: str) -> bool:
    return ip.startswith("127.") or ip == "::1"


def open_console(request):
    body = body_object(request)
    ctx = identify(request, require_key=False)
    user = auth.check_credentials(str(body.get("email") or ""), str(body.get("password") or ""), ctx)
    if not m.UserRole.objects.filter(user_id=user.id, role="admin").exists():
        raise fail(403, "Ce compte n'est pas administrateur.", "not_admin")
    code = str(body.get("code") or "").replace(" ", "")
    if not user.totp_enabled:
        # La première mise en place ne se fait que sur le serveur lui-même : un mot de passe
        # volé ne permet pas d'y brancher l'Authenticator d'un autre.
        if not _local(client_ip(request)):
            raise fail(403, "Activez d'abord Authenticator depuis le serveur lui-même "
                            "(ouvrez la console à l'adresse http://127.0.0.1:%s/console/)."
                       % settings.CONF["http_port"], "totp_setup_local_only")
        if not user.totp_secret:
            user.totp_secret = base64.b32encode(secrets.token_bytes(20)).decode().rstrip("=")
            user.save(update_fields=["totp_secret"])
        if not code:
            label = urllib.parse.quote(f"EECC Serveur:{user.email}")
            raise ApiError(401, {
                "error": "Ajoutez ce compte dans Authenticator, puis saisissez le code.",
                "error_code": "totp_setup",
                "secret": user.totp_secret,
                "uri": f"otpauth://totp/{label}?secret={user.totp_secret}&issuer=EECC%20Serveur",
            })
    if not code:
        raise fail(401, "Saisissez le code Authenticator.", "totp_required")
    if auth.by_account.blocked((user.email, ctx.ip)):
        raise fail(429, "Trop d'essais. Réessayez dans quelques minutes.", "too_many")
    step = totp_step(user.totp_secret, code, user.totp_last_step)
    if step is None:
        auth.by_account.hit((user.email, ctx.ip))
        raise fail(401, "Code Authenticator incorrect ou déjà utilisé.", "totp_wrong")
    user.totp_last_step, user.totp_enabled = step, True
    user.save(update_fields=["totp_last_step", "totp_enabled"])
    audit(user.id, "CONSOLE_LOGIN", "auth_users", user.id, ctx=ctx)
    return reply(auth.open_session(user, ctx, aal="aal2"))


def require_admin(request):
    ctx = identify(request, require_key=False)
    if not ctx.user_id or ctx.claims.get("aal") != "aal2" or "admin" not in ctx.roles:
        raise fail(403, "Accès réservé à l'administration.", "forbidden")
    if not m.AuthSession.objects.filter(id=ctx.claims.get("session_id"), user__banned=False).exists():
        raise fail(401, "Session fermée.", "session_not_found")
    return ctx


# --- Archive des directs -------------------------------------------------------------------
def session_dir(session_id: str) -> Path:
    if not session_id or len(session_id) > 80 or not all(c.isalnum() or c in "-_" for c in session_id):
        raise fail(404, "Direct introuvable")
    for root in config.archive_dirs(settings.CONF):
        if (root / session_id / "session.json").is_file():
            return root / session_id
    raise fail(404, "Direct introuvable")


def replay_url(session_id: str) -> str:
    return f"{settings.CONF['public_url'].rstrip('/')}/archive/{session_id}/replay.mp4"


def session_info(directory: Path) -> dict:
    info = config.read_json(directory / "session.json", {}) or {}
    info["id"] = directory.name
    info["published"] = (directory / "public").is_file()
    info["url"] = replay_url(directory.name) if (directory / "replay.mp4").is_file() else None
    return info


def lives() -> list:
    found = []
    for root in config.archive_dirs(settings.CONF):
        try:
            found += [d for d in root.iterdir() if (d / "session.json").is_file()]
        except OSError:
            continue  # disque absent : ses directs réapparaîtront à son retour
    return [session_info(d) for d in sorted(found, key=lambda d: d.name, reverse=True)[:500]]


def publish(directory: Path, published: bool, title: str | None = None) -> dict:
    info = session_info(directory)
    if published:
        if not info["url"]:
            raise fail(409, "La vidéo de ce direct n'est pas encore prête.")
        replay = add_replay(info["url"], (title or info.get("title") or "")[:180], (info.get("speaker") or "")[:120])
        (directory / "public").write_text(str(replay.pk), encoding="utf-8")
    else:
        for replay in m.PlatformReplay.objects.filter(url=replay_url(directory.name)):
            replay.delete()
        (directory / "public").unlink(missing_ok=True)
    return session_info(directory)


def register_replay(request):
    """Appelé par la passerelle quand la vidéo d'un direct est prête."""
    given = request.META.get("HTTP_X_EECC_INTERNAL", "")
    if not hmac.compare_digest(given.encode(), settings.CONF["internal_secret"].encode()):
        raise fail(404, "Not found")
    directory = session_dir(str(body_object(request).get("session_id") or ""))
    if settings.CONF.get("auto_publish_replay", True) and (directory / "replay.mp4").is_file():
        publish(directory, True)
    return reply({"ok": True})


# --- Pages de la console -------------------------------------------------------------------
def overview() -> dict:
    conf = settings.CONF
    disks = [server_info.folder_state(p) for p in config.archive_dirs(conf)]
    # Deux dossiers d'un même disque ne comptent qu'une fois.
    disks = list({Path(d["path"]).anchor: d for d in disks if d["available"]}.values())
    live = m.StudioLive.objects.filter(pk=1).first()
    try:
        stats = gateway.call("GET", "/stats", timeout=1.5)
    except (OSError, ValueError):
        stats = None
    day = datetime.now(timezone.utc) - timedelta(hours=24)
    sessions = lives()
    return {
        "disk_total_bytes": sum(d["total_bytes"] for d in disks),
        "disk_free_bytes": sum(d["free_bytes"] for d in disks),
        "archive_bytes": sum(s.get("size_bytes") or 0 for s in sessions),
        "lives_count": len(sessions),
        "live": None if live is None else {
            "is_live": live.is_live and live.updated_at > datetime.now(timezone.utc) - timedelta(seconds=45),
            "title": live.title, "speaker": live.speaker, "updated_at": live.updated_at},
        "gateway": stats,
        "users": m.Profile.objects.count(),
        "new_users_24h": m.Profile.objects.filter(created_at__gte=day).count(),
        "views_24h": m.ContentView.objects.filter(created_at__gte=day).count(),
        "comments_24h": m.ContentComment.objects.filter(created_at__gte=day).count(),
        "donations": [{"currency": r["currency"], "total": r["total"] or 0, "count": r["n"]} for r in
                      m.Donation.objects.filter(status="confirmed").values("currency")
                      .annotate(total=Sum("amount"), n=Count("id")).order_by("currency")],
        "public_url": conf["public_url"],
        "https": bool(conf.get("tls_cert")),
        "studio_secret_set": bool(conf.get("studio_secret_sha256")),
        "last_backup": (backup.listing() or [None])[0],
    }


def user_row(user: m.AuthUser, profile, roles: dict) -> dict:
    return {
        "id": str(user.id), "email": user.email, "display_name": profile.display_name if profile else None,
        "phone": profile.phone if profile else None, "otp_verified": bool(profile and profile.otp_verified),
        "roles": sorted(roles.get(user.id, [])), "banned": user.banned, "totp": user.totp_enabled,
        "created_at": user.created_at, "last_sign_in_at": user.last_sign_in_at,
    }


def users(request) -> list:
    search = (request.GET.get("search") or "").strip()[:100]
    found = m.AuthUser.objects.all()
    if search:
        matching = m.Profile.objects.filter(
            Q(display_name__icontains=search) | Q(phone__icontains=search)).values_list("id", flat=True)
        found = found.filter(Q(email__icontains=search) | Q(id__in=matching))
    found = list(found.order_by("-created_at")[:200])
    ids = [u.id for u in found]
    profiles = {p.id: p for p in m.Profile.objects.filter(id__in=ids)}
    roles: dict = {}
    for r in m.UserRole.objects.filter(user_id__in=ids):
        roles.setdefault(r.user_id, []).append(r.role)
    return [user_row(u, profiles.get(u.id), roles) for u in found]


def change_user(request, ctx, user_id: str) -> dict:
    try:
        key = uuid.UUID(user_id)
    except ValueError as error:
        raise fail(404, "Compte introuvable") from error
    user = m.AuthUser.objects.filter(id=key).first()
    if not user:
        raise fail(404, "Compte introuvable")
    body = body_object(request)
    with transaction.atomic():
        if "roles" in body:
            wanted = body["roles"]
            if not isinstance(wanted, list) or any(r not in ROLES for r in wanted):
                raise fail(400, "Rôle inconnu")
            if key == ctx.user_id and "admin" not in wanted:
                raise fail(400, "Vous ne pouvez pas retirer votre propre rôle d'administrateur.")
            m.UserRole.objects.filter(user_id=key).exclude(role__in=wanted).delete()
            for role in wanted:
                m.UserRole.objects.get_or_create(user_id=key, role=role, defaults={"assigned_by": ctx.user_id})
            audit(ctx.user_id, "ROLES_CHANGED", "auth_users", key, {"roles": wanted}, ctx)
        if "banned" in body:
            if key == ctx.user_id:
                raise fail(400, "Vous ne pouvez pas bloquer votre propre compte.")
            user.banned = bool(body["banned"])
            user.save(update_fields=["banned"])
            if user.banned:
                m.AuthSession.objects.filter(user=user).delete()
            audit(ctx.user_id, "USER_BLOCKED" if user.banned else "USER_UNBLOCKED", "auth_users", key, {}, ctx)
        if body.get("sign_out"):
            m.AuthSession.objects.filter(user=user).delete()
            audit(ctx.user_id, "USER_SIGNED_OUT", "auth_users", key, {}, ctx)
    roles = {key: list(m.UserRole.objects.filter(user_id=key).values_list("role", flat=True))}
    return user_row(user, m.Profile.objects.filter(id=key).first(), roles)


def table_page(request, ctx, name: str) -> dict:
    table = dynamic.table(name)
    if table is None:
        raise fail(404, "Table inconnue")
    try:
        offset = max(0, int(request.GET.get("offset", 0)))
        limit = max(1, min(100, int(request.GET.get("limit", 50))))
    except ValueError as error:
        raise fail(400, "offset et limit sont des nombres") from error
    fields = q.columns(table.model)
    order = "-created_at" if "created_at" in fields else "-pk"
    found = dynamic.objects(table.model).order_by(order)
    select = q.parse_select("*")
    return {"total": found.count(), "columns": [c for c in fields if c not in table.hidden],
            "deletable": name not in KEPT,
            "rows": [serialize(table, r, select, ctx) for r in found[offset:offset + limit]]}


def delete_row(ctx, name: str, key: str):
    table = dynamic.table(name)
    if table is None or name in KEPT:
        raise fail(403, "Ces lignes ne se suppriment pas depuis la console.")
    pk = q.convert(table.model._meta.pk, key)
    rows = list(table.model.objects.filter(pk=pk))
    for row in rows:
        row.delete()
    audit(ctx.user_id, "ROW_DELETED", name, key, {}, ctx)
    return {"deleted": len(rows)}


def table_list() -> list:
    names = [*TABLES, *dynamic.custom_names()]
    return [{"name": n, "rows": dynamic.table(n).model.objects.count()} for n in names]


def database_schema() -> dict:
    chosen, custom = dynamic.access(), set(dynamic.custom_names())
    tables = sqlconsole.schema()
    for table in tables:
        name = table["name"]
        table["kind"] = ("applications" if name in TABLES else "personnelle" if name in custom else "serveur")
        if name in custom:
            table["read"], table["write"] = chosen.get(name, ("admin", "admin"))
    return {"tables": tables}


def run_sql(request, ctx) -> dict:
    body = body_object(request)
    query = body.get("query")
    result = sqlconsole.run(query, bool(body.get("confirm")))
    if "confirm" not in result:
        audit(ctx.user_id, "SQL_WRITE" if result["wrote"] else "SQL_READ", "database", None,
              {"query": str(query)[:4000]}, ctx)
    return result


def change_access(request, ctx) -> dict:
    body = body_object(request)
    name, read, write = str(body.get("table") or ""), body.get("read"), body.get("write")
    if name not in dynamic.custom_names():
        raise fail(404, "Seules les tables créées avec l'éditeur SQL ont un accès réglable.")
    if read not in dynamic.READ or write not in dynamic.WRITE:
        raise fail(400, "Accès inconnu")
    m.TableAccess.objects.update_or_create(name=name, defaults={"read": read, "write": write})
    audit(ctx.user_id, "TABLE_ACCESS_CHANGED", name, None, {"read": read, "write": write}, ctx)
    return database_schema()


# --- Serveur : adresse, disques, régie, copies --------------------------------------------
def server_view() -> dict:
    conf = settings.CONF
    return {"public_url": conf["public_url"], "addresses": server_info.addresses(),
            "anon_key": conf["anon_key"], "studio_secret_set": bool(conf.get("studio_secret_sha256")),
            "backup_encrypted": bool(backup.passphrase()), "storage": server_info.storage()}


def change_server(request, ctx) -> dict:
    body = body_object(request)
    changed = [name for name in ("public_url", "studio_secret", "backup_phrase", "add_archive", "remove_archive")
               if body.get(name)]
    if "public_url" in changed:
        server_info.set_address(body["public_url"])
    if "studio_secret" in changed:
        server_info.refuse_during_live()
        server_info.set_studio_secret(body["studio_secret"])
    if "backup_phrase" in changed:
        server_info.set_backup_phrase(body["backup_phrase"])
    if "add_archive" in changed:
        server_info.add_archive(body["add_archive"])
    if "remove_archive" in changed:
        server_info.remove_archive(body["remove_archive"])
    audit(ctx.user_id, "SERVER_CHANGED", "server", None, {"names": changed}, ctx)
    return server_view()


# --- Première mise en route ---------------------------------------------------------------
def _same_pc(request) -> bool:
    """Depuis ce PC, et pas depuis une page d'un autre site ouverte dans son navigateur."""
    origin = request.META.get("HTTP_ORIGIN")
    if origin and urllib.parse.urlsplit(origin).hostname not in ("127.0.0.1", "localhost", "::1"):
        return False
    return _local(client_ip(request))


def first_setup(request):
    needed = not m.UserRole.objects.filter(role="admin").exists()
    if request.method == "GET":
        here = _same_pc(request)
        return reply({"needs_setup": needed, "here": here,
                      "addresses": server_info.addresses() if needed and here else [],
                      "public_url": settings.CONF["public_url"] if needed and here else ""})
    if not _same_pc(request):
        raise fail(403, "La première mise en route se fait sur le PC du serveur : "
                        "http://127.0.0.1:%s/console/" % settings.CONF["http_port"], "setup_local_only")
    if not needed:
        raise fail(409, "Le serveur a déjà un administrateur.", "setup_done")
    body = body_object(request)
    email = str(body.get("email") or "").strip().lower()
    password = str(body.get("password") or "")
    if "@" not in email or len(email) > 200:
        raise fail(400, "Adresse e-mail invalide.")
    if len(password) < 10 or len(password) > 200:
        raise fail(400, "Le mot de passe compte au moins 10 caractères.")
    if body.get("public_url"):
        server_info.set_address(body["public_url"])
    with transaction.atomic():
        user = m.AuthUser.objects.filter(email=email).first()
        if user is None:
            user = auth.create_user(email, password, {}, role="admin")
        else:
            user.password, user.banned, user.legacy = make_password(password), False, False
            user.save()
        m.UserRole.objects.get_or_create(user_id=user.id, role="admin")
        m.Profile.objects.filter(id=user.id).update(otp_verified=True)
    audit(user.id, "SERVER_FIRST_SETUP", "auth_users", user.id)
    return reply({"ok": True})


def settings_view() -> dict:
    conf, partners = settings.CONF, config.partners()
    return {
        "public_url": conf["public_url"],
        "studio_secret_set": bool(conf.get("studio_secret_sha256")),
        # Jamais la valeur d'une clé : seulement si elle est saisie.
        "partners": {name: bool(partners.get(name)) for name in PARTNER_KEYS},
        "restream": [{"name": r.get("name", ""), "url": r.get("url", ""), "key_set": bool(r.get("key")),
                      "vertical": bool(r.get("vertical")), "enabled": bool(r.get("enabled", True))}
                     for r in partners.get("restream", [])],
        "auto_publish_replay": conf.get("auto_publish_replay", True),
        "renditions": conf.get("renditions", []),
    }


def change_settings(request, ctx) -> dict:
    body = body_object(request)
    partners = config.partners()
    changed = []
    for name, value in (body.get("partners") or {}).items():
        if name not in PARTNER_KEYS or not isinstance(value, str) or len(value) > 500:
            raise fail(400, f"Réglage inconnu : {name}")
        if name.endswith("_URL") and value and not value.startswith("https://"):
            raise fail(400, f"{name} doit commencer par https://")
        if value:
            partners[name] = value.strip()
        else:
            partners.pop(name, None)
        changed.append(name)
    if "restream" in body:
        previous = {r.get("name"): r for r in partners.get("restream", [])}
        entries = []
        for item in body["restream"][:6]:
            name, url = str(item.get("name") or "").strip()[:40], str(item.get("url") or "").strip()[:300]
            if not name or not url.startswith(("rtmp://", "rtmps://")) or any(c in url for c in ' "|[]'):
                raise fail(400, "Chaque destination a un nom et une adresse rtmp:// ou rtmps://")
            key = str(item.get("key") or "").strip()[:300] or previous.get(name, {}).get("key", "")
            if any(c in key for c in ' "|[]'):
                raise fail(400, "Clé de diffusion illisible")
            entries.append({"name": name, "url": url, "key": key, "vertical": bool(item.get("vertical")),
                            "enabled": bool(item.get("enabled", True))})
        partners["restream"] = entries
        changed.append("restream")
    if changed:
        config.save_partners(partners)
    if "auto_publish_replay" in body:
        conf = config.read_json(config.data_dir() / "config.json", {})
        conf["auto_publish_replay"] = settings.CONF["auto_publish_replay"] = bool(body["auto_publish_replay"])
        config.write_json(config.data_dir() / "config.json", conf)
        changed.append("auto_publish_replay")
    audit(ctx.user_id, "SETTINGS_CHANGED", "server", None, {"names": changed}, ctx)
    return settings_view()


def view(request, path: str):
    method = request.method
    if path == "setup" and method in ("GET", "POST"):
        return first_setup(request)
    if path == "session" and method == "POST":
        return open_console(request)
    if path == "refresh" and method == "POST":
        token = str(body_object(request).get("refresh_token") or "")
        return reply(auth.refresh(token, identify(request, require_key=False)))
    ctx = require_admin(request)
    if path == "logout" and method == "POST":
        m.AuthSession.objects.filter(id=ctx.claims.get("session_id")).delete()
        return reply({"ok": True})
    parts = path.strip("/").split("/")
    route = (method, parts[0], len(parts))

    if route == ("GET", "overview", 1):
        return reply(overview())
    if route == ("GET", "lives", 1):
        return reply(lives())
    if route == ("PATCH", "lives", 2):
        body = body_object(request)
        directory = session_dir(parts[1])
        result = publish(directory, bool(body.get("published")), body.get("title"))
        audit(ctx.user_id, "LIVE_PUBLISHED" if result["published"] else "LIVE_HIDDEN", "live", parts[1], {}, ctx)
        return reply(result)
    if route == ("DELETE", "lives", 2):
        directory = session_dir(parts[1])
        if (config.read_json(directory / "session.json", {}) or {}).get("status") == "recording":
            raise fail(409, "Ce direct est en cours.")
        publish(directory, False)
        shutil.rmtree(directory)
        audit(ctx.user_id, "LIVE_DELETED", "live", parts[1], {}, ctx)
        return reply({"deleted": True})
    if route == ("GET", "users", 1):
        return reply(users(request))
    if route == ("PATCH", "users", 2):
        return reply(change_user(request, ctx, parts[1]))
    if route == ("GET", "tables", 1):
        return reply(table_list())
    if route == ("GET", "tables", 2):
        return reply(table_page(request, ctx, parts[1]))
    if route == ("DELETE", "tables", 3):
        return reply(delete_row(ctx, parts[1], parts[2]))
    if route == ("GET", "audit", 1):
        rows = m.AuditLog.objects.order_by("-id")[:200]
        emails = dict(m.Profile.objects.filter(id__in=[r.actor_id for r in rows if r.actor_id])
                      .values_list("id", "email"))
        return reply([{"created_at": r.created_at, "actor": emails.get(r.actor_id), "action": r.action,
                       "entity_type": r.entity_type, "entity_id": r.entity_id, "ip": r.ip_address} for r in rows])
    if route == ("GET", "schema", 1):
        return reply(database_schema())
    if route == ("POST", "sql", 1):
        return reply(run_sql(request, ctx))
    if route == ("PUT", "access", 1):
        return reply(change_access(request, ctx))
    if route == ("GET", "server", 1):
        return reply(server_view())
    if route == ("PUT", "server", 1):
        return reply(change_server(request, ctx))
    if route == ("GET", "settings", 1):
        return reply(settings_view())
    if route == ("PUT", "settings", 1):
        return reply(change_settings(request, ctx))
    if parts[0] == "bans" and method in ("GET", "DELETE") and len(parts) == 1:
        try:
            result = gateway.call(method, "/bans")
        except (OSError, ValueError) as error:
            raise fail(502, "La passerelle ne répond pas.") from error
        if method == "DELETE":
            audit(ctx.user_id, "BANS_CLEARED", "server", None, {}, ctx)
        return reply(result)
    if route == ("GET", "backups", 1):
        return reply({"items": backup.listing(), "encrypted": bool(backup.passphrase() and backup.gateway_exe())})
    if route == ("POST", "backups", 1):
        made = backup.create()
        audit(ctx.user_id, "BACKUP_CREATED", "server", made.name, {}, ctx)
        return reply({"name": made.name, "items": backup.listing()})
    raise fail(404, "Not found")
