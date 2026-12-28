"""/rest/v1/rpc/<nom> : les procédures que les applications appellent."""
import hashlib
import re
from datetime import timedelta
from decimal import Decimal

from django.conf import settings
from django.db import transaction
from django.db.models import Count, Max, Q, Sum
from django.db.models.functions import TruncDate
from django.utils import timezone

from core import models as m
from core import query as q
from core import triggers
from core.web import Throttle, body_object, empty, identify, reply, rest_error, studio_secret_ok

VIEW_TYPES = ("live", "podcast", "audio_summary", "sermon_text", "short_video", "replay")
view_limit = Throttle(120, 60)
join_limit = Throttle(30, 60)
PROCEDURES: dict = {}


def procedure(*required, optional=(), studio=False):
    def register(function):
        PROCEDURES[function.__name__] = (function, set(required), set(optional), studio)
        return function
    return register


def refused(message: str):
    return rest_error(400, "P0001", message)


def text(value, limit: int) -> str:
    return str(value or "").strip()[:limit]


def row_json(row, hidden=()) -> dict:
    return {name: getattr(row, name) for name in q.columns(type(row)) if name not in hidden}


# --- Direct ------------------------------------------------------------------------
def _studio_live() -> m.StudioLive:
    return m.StudioLive.objects.get_or_create(pk=1)[0]


def _end_live_events(now) -> None:
    for event in m.Event.objects.filter(status="live"):
        event.status, event.end_time, event.updated_at = "ended", now, now
        event.save()


@procedure("p_title", "p_speaker", "p_url", "p_live", studio=True)
def publish_studio_live(ctx, p_title, p_speaker, p_url, p_live):
    now = timezone.now()
    with transaction.atomic():
        row = _studio_live()
        row.is_live = bool(p_live)
        row.title, row.speaker = text(p_title, 180), text(p_speaker, 120)
        row.playback_url = q.rebase(text(p_url, 500)) or None
        row.updated_at = now
        row.save()
        if row.is_live and row.playback_url:
            _end_live_events(now)
            m.Event.objects.create(title=row.title or "Culte en direct", description=row.speaker,
                                   start_time=now, status="live", live_stream_url=row.playback_url)
        elif not row.is_live:
            _end_live_events(now)
        state = {"live": row.is_live, "title": row.title, "speaker": row.speaker}
        transaction.on_commit(lambda: triggers.gateway.send("/live/state", state))
    return row_json(row)


@procedure("p_title", "p_speaker", "p_theme", studio=True)
def studio_set_live_caption(ctx, p_title, p_speaker, p_theme):
    now = timezone.now()
    with transaction.atomic():
        row = _studio_live()
        row.title, row.speaker, row.theme = text(p_title, 180), text(p_speaker, 120), text(p_theme, 180)
        row.updated_at = now
        row.save()
        for event in m.Event.objects.filter(status="live"):
            event.title = row.title or event.title
            event.description = row.speaker or event.description
            event.updated_at = now
            event.save()
    return row_json(row)


@procedure(studio=True)
def studio_live_heartbeat(ctx):
    row = m.StudioLive.objects.filter(pk=1, is_live=True).first()
    if not row:
        return False
    row.updated_at = timezone.now()
    row.save()
    return True


@procedure()
def get_studio_live(ctx):
    row = _studio_live()
    fresh = row.updated_at > timezone.now() - triggers.LIVE_STALE
    return [{
        "id": 1, "is_live": bool(row.is_live and row.playback_url and fresh), "title": row.title,
        "speaker": row.speaker, "theme": row.theme, "playback_url": row.playback_url,
        "updated_at": row.updated_at, "stale": bool(row.is_live and not fresh),
    }]


@procedure(optional=("p_after_id",))
def get_live_feed(ctx, p_after_id=0):
    try:
        after = max(0, int(p_after_id or 0))
    except (ValueError, TypeError) as error:
        raise rest_error(400, "22P02", "p_after_id must be a number") from error
    now = timezone.now()
    rows = m.LiveFeed.objects.filter(id__gt=after, created_at__gt=now - timedelta(hours=3)).order_by("id")[:100]
    return [{"id": r.id, "kind": r.kind, "title": r.title, "body": r.body,
             "age_seconds": max(0, int((now - r.created_at).total_seconds()))} for r in rows]


# --- Contenus envoyés par la régie ----------------------------------------------------
# table → (modèle, colonnes acceptées, valeurs d'un nouvel élément)
CONTENT = {
    "sermons": (m.Sermon, ("title", "speaker", "date", "theme", "scripture_refs", "summary", "full_transcript",
                           "podcast_url", "cover_image_url", "is_published", "reading_time_minutes",
                           "podcast_duration_seconds"), {"title": "Sans titre", "speaker": "EECC"}),
    "audio_summaries": (m.AudioSummary, ("title", "speaker", "date", "description", "audio_url",
                                         "duration_seconds", "cover_image_url", "is_published"),
                        {"title": "Capsule", "speaker": "EECC", "audio_url": ""}),
    "short_videos": (m.ShortVideo, ("title", "description", "speaker", "date", "video_url", "thumbnail_url",
                                    "duration_seconds", "aspect_ratio", "is_published"),
                     {"title": "Clip", "video_url": ""}),
    "event_banners": (m.EventBanner, ("title", "subtitle", "image_url", "link_url", "display_order",
                                      "is_published"), {"title": "Affiche", "image_url": ""}),
    "photo_albums": (m.PhotoAlbum, ("title", "description", "date", "cover_image_url", "photo_count",
                                    "is_published"), {"title": "Album"}),
    "album_photos": (m.AlbumPhoto, ("album_id", "photo_url", "thumbnail_url", "caption", "display_order",
                                    "is_published"), {"photo_url": ""}),
}


def _content(kind):
    if kind not in CONTENT:
        raise refused("Type de contenu inconnu")
    return CONTENT[kind]


@procedure("p_kind", "p_row", studio=True)
def studio_save_content(ctx, p_kind, p_row):
    model, accepted, fresh = _content(p_kind)
    if not isinstance(p_row, dict):
        raise refused("Contenu illisible")
    data = dict(p_row)
    # Anciens noms que la régie envoie encore.
    if p_kind == "sermons":
        data.setdefault("podcast_url", data.get("audio_url"))
        data.setdefault("podcast_duration_seconds", data.get("duration_seconds"))
    fields = q.columns(model)
    values = {name: q.convert(fields[name], data[name]) for name in accepted
              if data.get(name) not in (None, "")}
    with transaction.atomic():
        item = None
        if data.get("id"):
            key = q.convert(fields["id"], data["id"])
            item = model.objects.filter(pk=key).first()
            values["id"] = key
        if item is None:
            values = {**fresh, **values}
            if p_kind == "album_photos" and not m.PhotoAlbum.objects.filter(pk=values.get("album_id")).exists():
                raise refused("Album introuvable")
            item = model(**values)
            item.save(force_insert=True)
        else:
            for name, value in values.items():
                setattr(item, name, value)
            if "updated_at" in fields:
                item.updated_at = timezone.now()
            item.save()
    return str(item.pk)


@procedure("p_kind", "p_id", studio=True)
def studio_remove_content(ctx, p_kind, p_id):
    model = _content(p_kind)[0]
    for item in model.objects.filter(pk=q.convert(q.columns(model)["id"], p_id)):
        item.delete()
    return None


PLATFORMS = (("youtube", r"(youtube\.com|youtu\.be)"), ("facebook", r"(facebook\.com|fb\.watch|fb\.com)"),
             ("tiktok", r"tiktok\.com"), ("vimeo", r"vimeo\.com"))


def platform_of(url: str) -> str:
    for name, pattern in PLATFORMS:
        if re.search(r"(^|[/.])" + pattern + r"(/|$|:)", url, re.IGNORECASE):
            return name
    return "other"


def add_replay(url: str, title: str, speaker: str) -> m.PlatformReplay:
    """Rattache un replay au culte du même titre, au dernier direct, ou à un nouveau culte."""
    now = timezone.now()
    with transaction.atomic():
        replay = m.PlatformReplay.objects.filter(url=url).first()
        if replay:
            replay.availability_status, replay.last_checked_at, replay.updated_at = "available", now, now
            replay.save()
            return replay
        if title:
            event = m.Event.objects.filter(
                title__iexact=title, start_time__gt=now - timedelta(days=7)).order_by("-start_time").first()
        else:
            event = m.Event.objects.filter(status__in=("live", "ended")).order_by("-start_time").first()
        if event is None:
            event = m.Event.objects.create(title=title or "Culte EECC", description=speaker or None,
                                           start_time=now, status="ended")
        return m.PlatformReplay.objects.create(event=event, platform=platform_of(url), url=url,
                                               availability_status="available", last_checked_at=now)


@procedure("p_url", optional=("p_title", "p_speaker"), studio=True)
def studio_publish_replay(ctx, p_url, p_title="", p_speaker=""):
    url = q.rebase(str(p_url or "").strip())
    own = url.startswith(settings.CONF["public_url"].rstrip("/") + "/") and " " not in url
    if not own and not re.match(r"^https://[^ ]+$", url, re.IGNORECASE):
        raise refused("Lien de replay invalide : il doit commencer par https://")
    return str(add_replay(url, text(p_title, 180), text(p_speaker, 120)).pk)


@procedure("p_id", studio=True)
def studio_delete_replay(ctx, p_id):
    key = q.convert(q.columns(m.PlatformReplay)["id"], p_id)
    found = list(m.PlatformReplay.objects.filter(pk=key))
    for replay in found:
        replay.delete()
    return bool(found)


# --- Caméras ---------------------------------------------------------------------------
def _sha(value) -> str:
    return hashlib.sha256(str(value or "").encode()).hexdigest()


@procedure("p_session_code", "p_session_token", "p_studio_name", "p_studio_host", "p_router_gateway",
           optional=("p_router_port", "p_max_cameras"), studio=True)
def studio_upsert_router_session(ctx, p_session_code, p_session_token, p_studio_name, p_studio_host,
                                 p_router_gateway, p_router_port=8089, p_max_cameras=32):
    now = timezone.now()
    code = text(p_session_code, 64)
    if not code:
        raise refused("Code de session manquant")
    fields = q.columns(m.CameraRouterSession)
    with transaction.atomic():
        m.CameraRouterSession.objects.filter(is_active=True).exclude(session_code=code).update(
            is_active=False, updated_at=now)
        row, _ = m.CameraRouterSession.objects.update_or_create(session_code=code, defaults={
            "session_token_hash": _sha(p_session_token),
            "studio_name": text(p_studio_name, 120) or "EECC Studio",
            "studio_host": text(p_studio_host, 120) or "0.0.0.0",
            "router_gateway": text(p_router_gateway, 120) or None,
            "router_port": q.convert(fields["router_port"], p_router_port or 8089),
            "max_cameras": max(1, q.convert(fields["max_cameras"], p_max_cameras or 32)),
            "is_active": True, "expires_at": now + timedelta(hours=24), "updated_at": now,
        })
    return row_json(row, hidden=("session_token_hash",))


@procedure("p_session_code", "p_session_token", "p_device_id", "p_device_name",
           optional=("p_platform", "p_local_ip", "p_stream_url", "p_video_settings", "p_is_muted"))
def camera_join_router_session(ctx, p_session_code, p_session_token, p_device_id, p_device_name,
                               p_platform="mobile", p_local_ip=None, p_stream_url=None,
                               p_video_settings=None, p_is_muted=False):
    if not join_limit.take(ctx.ip):
        raise rest_error(429, "too_many_requests", "Too many requests")
    now = timezone.now()
    session = m.CameraRouterSession.objects.filter(
        session_code=str(p_session_code), is_active=True, expires_at__gt=now).first()
    if not session:
        raise refused("Session routeur introuvable ou expirée")
    if session.session_token_hash != _sha(p_session_token):
        raise refused("Jeton de session caméra invalide")
    device_id = text(p_device_id, 120)
    if not device_id:
        raise refused("Identifiant de caméra manquant")
    device = m.CameraRouterDevice.objects.filter(session=session, device_id=device_id).first()
    if device is None:
        if m.CameraRouterDevice.objects.filter(session=session).count() >= session.max_cameras:
            raise refused("Nombre maximal de caméras atteint")
        device = m.CameraRouterDevice(session=session, device_id=device_id)
    device.device_name = text(p_device_name, 120) or "EECC Cam"
    device.platform = text(p_platform, 40) or "mobile"
    device.local_ip = text(p_local_ip, 64) or device.local_ip
    device.stream_url = text(p_stream_url, 300) or device.stream_url
    device.is_connected, device.is_muted = True, bool(p_is_muted)
    device.video_settings = p_video_settings if isinstance(p_video_settings, dict) else {}
    device.last_heartbeat_at = device.updated_at = now
    device.save()
    return {"session_id": str(session.pk), "session_code": session.session_code,
            "studio_name": session.studio_name, "studio_host": session.studio_host,
            "router_gateway": session.router_gateway, "router_port": session.router_port,
            "device_row_id": str(device.pk), "connected": True}


# --- Audience et trésorerie ------------------------------------------------------------
@procedure("p_content_type", "p_content_id", optional=("p_content_title", "p_viewer_key"))
def record_content_view(ctx, p_content_type, p_content_id, p_content_title="", p_viewer_key=None):
    if p_content_type not in VIEW_TYPES:
        raise rest_error(400, "23514", "invalid content_type")
    if not view_limit.take(ctx.ip):
        raise rest_error(429, "too_many_requests", "Too many requests")
    m.ContentView.objects.create(
        content_type=p_content_type, content_id=text(p_content_id, 120),
        content_title=str(p_content_title or "")[:200], user_id=ctx.user_id,
        viewer_key=str(p_viewer_key or "")[:120] or None)
    return None


@procedure(optional=("p_days",))
def get_studio_analytics(ctx, p_days=30):
    if not ctx.has("treasurer"):
        raise refused("Accès refusé (Rôle Admin ou Trésorier requis)")
    try:
        days = max(1, min(365, int(p_days or 30)))
    except (ValueError, TypeError):
        days = 30
    now = timezone.now()
    since = now - timedelta(days=days)
    recent = m.ContentView.objects.filter(content_type="live", created_at__gte=now - timedelta(hours=24))
    viewers = {str(v.user_id or v.viewer_key or v.id) for v in recent.only("id", "user_id", "viewer_key")}

    stats: dict = {}
    sources = (("views", m.ContentView.objects.all()),
               ("comments", m.ContentComment.objects.filter(is_hidden=False)))
    for key, source in sources:
        for r in source.values("content_type", "content_id").annotate(n=Count("id"), title=Max("content_title")):
            item = stats.setdefault((r["content_type"], r["content_id"]), {
                "content_type": r["content_type"], "content_id": r["content_id"],
                "content_title": "", "views": 0, "comments": 0})
            item[key] = r["n"]
            item["content_title"] = item["content_title"] or r["title"] or ""
    for item in stats.values():
        item["content_title"] = item["content_title"] or item["content_id"]

    confirmed, pending = Q(status="confirmed"), Q(status="pending")
    by_currency = [{
        "currency": r["currency"], "confirmed_total": r["confirmed"] or 0,
        "pending_total": r["pending"] or 0, "confirmed_count": r["n"],
    } for r in m.Donation.objects.values("currency").annotate(
        confirmed=Sum("amount", filter=confirmed), pending=Sum("amount", filter=pending),
        n=Count("id", filter=confirmed)).order_by("currency")]

    return {
        "total_users": m.Profile.objects.count(),
        "verified_users": m.Profile.objects.filter(otp_verified=True).count(),
        "live_viewers_24h": len(viewers),
        "total_views": m.ContentView.objects.count(),
        "total_comments": m.ContentComment.objects.filter(is_hidden=False).count(),
        "signups_daily": [{"day": r["day"].isoformat(), "count": r["n"]} for r in
                          m.Profile.objects.filter(created_at__gte=since).annotate(day=TruncDate("created_at"))
                          .values("day").annotate(n=Count("id")).order_by("day")],
        "content_stats": sorted(stats.values(), key=lambda i: -(i["views"] + i["comments"]))[:100],
        "donations_by_currency": by_currency,
        "donations_daily": [{"day": r["day"].isoformat(), "currency": r["currency"],
                             "total": r["total"], "count": r["n"]} for r in
                            m.Donation.objects.filter(confirmed, created_at__gte=since)
                            .annotate(day=TruncDate("created_at")).values("day", "currency")
                            .annotate(total=Sum("amount"), n=Count("id")).order_by("day")],
    }


def mask_email(email: str) -> str:
    user, at, domain = (email or "").partition("@")
    return f"{user[:2]}***@{domain}" if at and user and domain else "***@***"


@procedure()
def get_admin_security_status(ctx):
    role = "admin" if "admin" in ctx.roles else "treasurer" if "treasurer" in ctx.roles else None
    if role is None:
        raise refused("Accès refusé : rôle administrateur ou trésorier requis")
    conf = m.TreasurySettings.objects.get_or_create(pk=1)[0]
    email = (conf.verified_security_email or "").strip()
    configured = len(email) > 3
    return {"role": role, "otp_configured": configured, "requires_otp": configured,
            "masked_email": mask_email(email) if configured and "@" in email else None,
            "otp_validity_minutes": conf.otp_validity_minutes or 5}


def treasury_available_balance(currency: str, exclude=None) -> Decimal:
    received = m.Donation.objects.filter(status="confirmed", currency=currency).aggregate(
        a=Sum("amount"), f=Sum("provider_fee"))
    engaged = m.WithdrawalRequest.objects.filter(
        currency=currency, status__in=("pending_otp", "otp_verified", "processing", "completed", "pending"))
    if exclude:
        engaged = engaged.exclude(pk=exclude)
    spent = engaged.aggregate(g=Sum("amount_gross"))["g"] or Decimal(0)
    return (received["a"] or Decimal(0)) - (received["f"] or Decimal(0)) - spent


def view(request, name: str):
    ctx = identify(request)
    entry = PROCEDURES.get(name)
    if request.method == "POST":
        args = body_object(request)
    elif request.method == "GET":
        args = {k: v for k, v in request.GET.items() if k != "apikey"}
    else:
        raise rest_error(405, "method_not_allowed", "Method not allowed")
    if entry is None:
        raise rest_error(404, "PGRST202", f"Could not find the function public.{name}")
    function, required, optional, studio = entry
    secret = args.pop("p_secret", None) if studio else None
    if set(args) - required - optional or required - set(args):
        raise rest_error(404, "PGRST202", f"Could not find the function public.{name} with these parameters")
    if studio and not studio_secret_ok(secret):
        raise refused("Secret de régie refusé")
    result = function(ctx, **args)
    return empty() if result is None else reply(result)
