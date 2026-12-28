"""La base de l'écosystème EECC : mêmes noms de tables et de colonnes que Supabase."""
import uuid

from django.db import models
from django.utils import timezone


def now():
    return timezone.now()


def today():
    return timezone.now().date()


class UUIDModel(models.Model):
    id = models.UUIDField(primary_key=True, default=uuid.uuid4, editable=False)

    class Meta:
        abstract = True


class Singleton(models.Model):
    id = models.IntegerField(primary_key=True, default=1)

    class Meta:
        abstract = True


def text(**kw):
    return models.TextField(null=True, blank=True, **kw)


def stamp():
    return models.DateTimeField(default=now)


# --- Comptes (l'équivalent d'auth.users) -----------------------------------------
class AuthUser(UUIDModel):
    email = models.TextField(unique=True)
    password = models.TextField(default="")
    user_metadata = models.JSONField(default=dict)
    created_at = stamp()
    updated_at = stamp()
    last_sign_in_at = models.DateTimeField(null=True)
    banned = models.BooleanField(default=False)
    # Compte repris de Supabase : son mot de passe y est vérifié une dernière fois.
    legacy = models.BooleanField(default=False)
    totp_secret = models.TextField(default="")
    totp_enabled = models.BooleanField(default=False)
    totp_last_step = models.BigIntegerField(default=0)

    class Meta:
        db_table = "auth_users"


class AuthSession(UUIDModel):
    user = models.ForeignKey(AuthUser, models.CASCADE)
    aal = models.TextField(default="aal1")
    created_at = stamp()
    refreshed_at = stamp()
    user_agent = models.TextField(default="")
    ip = models.TextField(default="")

    class Meta:
        db_table = "auth_sessions"


class AuthRefreshToken(models.Model):
    token_hash = models.TextField(primary_key=True)
    session = models.ForeignKey(AuthSession, models.CASCADE)
    created_at = stamp()
    used_at = models.DateTimeField(null=True)

    class Meta:
        db_table = "auth_refresh_tokens"


# --- Personnes -------------------------------------------------------------------
class Profile(models.Model):
    id = models.UUIDField(primary_key=True)
    display_name = text()
    email = models.TextField(unique=True)
    phone = text()
    avatar_url = text()
    locale = models.TextField(default="fr")
    otp_verified = models.BooleanField(default=False)
    otp_verified_at = models.DateTimeField(null=True)
    registration_otp_hash = text()
    registration_otp_salt = text()
    registration_otp_expires_at = models.DateTimeField(null=True)
    registration_otp_attempts = models.IntegerField(default=0)
    created_at = stamp()
    updated_at = stamp()

    class Meta:
        db_table = "profiles"


class UserRole(UUIDModel):
    user = models.ForeignKey(Profile, models.CASCADE, related_name="roles")
    role = models.TextField(default="fidele")
    assigned_at = stamp()
    assigned_by = models.UUIDField(null=True)

    class Meta:
        db_table = "user_roles"
        unique_together = [("user", "role")]


# --- Vie de l'église ---------------------------------------------------------------
class Church(UUIDModel):
    name = models.TextField()
    description = text()
    address = models.TextField(default="")
    city = models.TextField(default="")
    country = models.TextField(default="RDC")
    phone = text()
    email = text()
    schedules = models.JSONField(default=list)
    latitude = models.FloatField(null=True)
    longitude = models.FloatField(null=True)
    is_main_campus = models.BooleanField(default=False)
    created_at = stamp()
    updated_at = stamp()

    class Meta:
        db_table = "churches"


class Event(UUIDModel):
    church = models.ForeignKey(Church, models.SET_NULL, null=True)
    title = models.TextField()
    description = text()
    start_time = stamp()
    end_time = models.DateTimeField(null=True)
    event_type = models.TextField(default="worship_service")
    status = models.TextField(default="scheduled")
    live_stream_url = text()
    created_at = stamp()
    updated_at = stamp()

    class Meta:
        db_table = "events"


class Sermon(UUIDModel):
    event = models.ForeignKey(Event, models.SET_NULL, null=True)
    title = models.TextField()
    speaker = models.TextField()
    date = models.DateField(default=today)
    theme = text()
    scripture_refs = text()
    summary = text()
    key_points = models.JSONField(default=list)
    is_published = models.BooleanField(default=True)
    full_transcript = text()
    reading_time_minutes = models.IntegerField(default=5)
    cover_image_url = text()
    podcast_url = text()
    podcast_duration_seconds = models.IntegerField(default=0)
    created_at = stamp()
    updated_at = stamp()

    class Meta:
        db_table = "sermons"


class MediaAsset(UUIDModel):
    sermon = models.ForeignKey(Sermon, models.CASCADE, null=True)
    title = models.TextField()
    type = models.TextField()
    drive_file_id = text()
    drive_web_url = text()
    drive_download_url = text()
    mime_type = text()
    size_bytes = models.BigIntegerField(null=True)
    duration_seconds = models.IntegerField(null=True)
    checksum_sha256 = text()
    status = models.TextField(default="uploading")
    hls_master_url = text()
    trickplay_vtt_url = text()
    subtitles_vtt_url = text()
    available_resolutions = models.JSONField(default=list)
    storage_bucket = text()
    storage_path = text()
    public_url = text()
    created_at = stamp()
    updated_at = stamp()

    class Meta:
        db_table = "media_assets"


class PlatformReplay(UUIDModel):
    event = models.ForeignKey(Event, models.CASCADE)
    platform = models.TextField(default="other")
    external_id = text()
    url = models.TextField()
    availability_status = models.TextField(default="unverified")
    last_checked_at = models.DateTimeField(null=True)
    created_at = stamp()
    updated_at = stamp()

    class Meta:
        db_table = "platform_replays"


class BibleBook(models.Model):
    id = models.IntegerField(primary_key=True)
    code = models.TextField(unique=True)
    name = models.TextField()
    testament = models.TextField(null=True)
    chapter_count = models.IntegerField()

    class Meta:
        db_table = "bible_books"


class BibleVerse(models.Model):
    book_code = models.TextField()
    chapter = models.IntegerField()
    verse = models.IntegerField()
    text = models.TextField()
    version = models.TextField(default="LSG_1910")

    class Meta:
        db_table = "bible_verses"
        unique_together = [("book_code", "chapter", "verse", "version")]


# --- Dons et trésorerie ------------------------------------------------------------
def money(**kw):
    return models.DecimalField(max_digits=14, decimal_places=2, **kw)


class Donation(UUIDModel):
    reference = models.TextField(unique=True)
    donor = models.ForeignKey(Profile, models.SET_NULL, null=True)
    donor_name = text()
    donor_email = text()
    donor_phone = text()
    amount = money()
    currency = models.TextField(default="USD")
    method = models.TextField(default="mobile_money")
    provider = models.TextField(default="maishapay")
    provider_transaction_id = text()
    provider_fee = money(default=0)
    status = models.TextField(default="pending")
    receipt_url = text()
    payment_channel = text()
    checkout_url = text()
    ussd_status = text()
    created_at = stamp()
    updated_at = stamp()

    class Meta:
        db_table = "donations"


class TreasurySettings(Singleton):
    verified_security_email = text()
    email_verification_status = models.TextField(default="pending")
    otp_validity_minutes = models.IntegerField(default=5)
    max_otp_attempts = models.IntegerField(default=5)
    updated_by = models.UUIDField(null=True)
    sender_email = text()
    admin_otp_hash = text()
    admin_otp_salt = text()
    admin_otp_expires_at = models.DateTimeField(null=True)
    admin_otp_attempts = models.IntegerField(default=0)
    updated_at = stamp()

    class Meta:
        db_table = "treasury_settings"


class WithdrawalRequest(UUIDModel):
    reference = models.TextField(unique=True)
    requested_by = models.UUIDField()
    amount_gross = money()
    fee = money(default=0)
    amount_net = money()
    currency = models.TextField(default="USD")
    destination_account = models.TextField()
    destination_provider = models.TextField()
    status = models.TextField(default="draft")
    otp_hash = text()
    otp_salt = text()
    otp_attempts = models.IntegerField(default=0)
    otp_expires_at = models.DateTimeField(null=True)
    otp_verified_at = models.DateTimeField(null=True)
    provider_reference = text()
    failure_reason = text()
    processed_at = models.DateTimeField(null=True)
    created_at = stamp()
    updated_at = stamp()

    class Meta:
        db_table = "withdrawal_requests"


class AuditLog(models.Model):
    actor_id = models.UUIDField(null=True)
    action = models.TextField()
    entity_type = models.TextField()
    entity_id = text()
    metadata = models.JSONField(default=dict)
    ip_address = text()
    user_agent = text()
    created_at = stamp()

    class Meta:
        db_table = "audit_logs"


# --- Écoute et contenus ------------------------------------------------------------
class PlaybackProgress(UUIDModel):
    user_id = models.UUIDField()
    media = models.ForeignKey(MediaAsset, models.CASCADE)
    position_seconds = models.IntegerField(default=0)
    duration_seconds = models.IntegerField(default=0)
    completed = models.BooleanField(default=False)
    device_name = text()
    updated_at = stamp()

    class Meta:
        db_table = "playback_progress"
        unique_together = [("user_id", "media")]


class ServiceChapter(UUIDModel):
    media = models.ForeignKey(MediaAsset, models.CASCADE, null=True)
    event = models.ForeignKey(Event, models.CASCADE, null=True)
    title = models.TextField()
    category = models.TextField()
    start_seconds = models.IntegerField()
    end_seconds = models.IntegerField(null=True)
    created_at = stamp()

    class Meta:
        db_table = "service_chapters"


class AudioSummary(UUIDModel):
    sermon = models.ForeignKey(Sermon, models.CASCADE, null=True)
    title = models.TextField()
    speaker = models.TextField()
    date = models.DateField(default=today)
    description = text()
    audio_url = models.TextField()
    storage_path = text()
    duration_seconds = models.IntegerField(default=0)
    cover_image_url = text()
    is_published = models.BooleanField(default=True)
    listen_count = models.IntegerField(default=0)
    created_at = stamp()
    updated_at = stamp()

    class Meta:
        db_table = "audio_summaries"


class ShortVideo(UUIDModel):
    sermon = models.ForeignKey(Sermon, models.SET_NULL, null=True)
    title = models.TextField()
    description = text()
    speaker = text()
    date = models.DateField(default=today)
    video_url = models.TextField()
    storage_path = text()
    thumbnail_url = text()
    duration_seconds = models.IntegerField(default=0)
    aspect_ratio = models.TextField(default="9:16")
    is_published = models.BooleanField(default=True)
    view_count = models.IntegerField(default=0)
    created_at = stamp()
    updated_at = stamp()

    class Meta:
        db_table = "short_videos"


class EventBanner(UUIDModel):
    event = models.ForeignKey(Event, models.SET_NULL, null=True)
    title = models.TextField()
    subtitle = text()
    image_url = models.TextField()
    storage_path = text()
    link_url = text()
    start_date = models.DateField(default=today)
    end_date = models.DateField(null=True)
    display_order = models.IntegerField(default=0)
    is_published = models.BooleanField(default=True)
    click_count = models.IntegerField(default=0)
    created_at = stamp()
    updated_at = stamp()

    class Meta:
        db_table = "event_banners"


class PhotoAlbum(UUIDModel):
    event = models.ForeignKey(Event, models.SET_NULL, null=True)
    title = models.TextField()
    description = text()
    date = models.DateField(default=today)
    cover_image_url = text()
    photo_count = models.IntegerField(default=0)
    is_published = models.BooleanField(default=True)
    created_at = stamp()
    updated_at = stamp()

    class Meta:
        db_table = "photo_albums"


class AlbumPhoto(UUIDModel):
    album = models.ForeignKey(PhotoAlbum, models.CASCADE)
    photo_url = models.TextField()
    thumbnail_url = text()
    storage_path = text()
    caption = text()
    display_order = models.IntegerField(default=0)
    width = models.IntegerField(default=1920)
    height = models.IntegerField(default=1080)
    file_size_bytes = models.BigIntegerField(default=0)
    is_published = models.BooleanField(default=True)
    created_at = stamp()

    class Meta:
        db_table = "album_photos"


# --- Direct ------------------------------------------------------------------------
class StudioLive(Singleton):
    is_live = models.BooleanField(default=False)
    title = models.TextField(default="", blank=True)
    speaker = models.TextField(default="", blank=True)
    theme = models.TextField(default="", blank=True)
    playback_url = text()
    updated_at = stamp()

    class Meta:
        db_table = "studio_live"


class LiveFeed(models.Model):
    created_at = stamp()
    kind = models.TextField()
    title = models.TextField(default="", blank=True)
    body = models.TextField(default="", blank=True)

    class Meta:
        db_table = "live_feed"


class CameraRouterSession(UUIDModel):
    session_code = models.TextField(unique=True)
    session_token_hash = models.TextField()
    studio_name = models.TextField(default="EECC Studio")
    studio_host = models.TextField(default="0.0.0.0")
    router_gateway = text()
    router_port = models.IntegerField(default=8089)
    max_cameras = models.IntegerField(default=32)
    is_active = models.BooleanField(default=True)
    expires_at = stamp()
    created_at = stamp()
    updated_at = stamp()

    class Meta:
        db_table = "camera_router_sessions"


class CameraRouterDevice(UUIDModel):
    session = models.ForeignKey(CameraRouterSession, models.CASCADE)
    device_id = models.TextField()
    device_name = models.TextField()
    platform = models.TextField(default="mobile")
    local_ip = text()
    stream_url = text()
    is_connected = models.BooleanField(default=True)
    is_muted = models.BooleanField(default=False)
    video_settings = models.JSONField(default=dict)
    last_heartbeat_at = stamp()
    created_at = stamp()
    updated_at = stamp()

    class Meta:
        db_table = "camera_router_devices"
        unique_together = [("session", "device_id")]


# --- Audience ----------------------------------------------------------------------
class ContentView(models.Model):
    content_type = models.TextField()
    content_id = models.TextField()
    content_title = models.TextField(default="", blank=True)
    user_id = models.UUIDField(null=True)
    viewer_key = text()
    created_at = stamp()

    class Meta:
        db_table = "content_views"
        indexes = [models.Index(fields=["content_type", "created_at"])]


class ContentComment(UUIDModel):
    content_type = models.TextField()
    content_id = models.TextField()
    content_title = models.TextField(default="", blank=True)
    user_id = models.UUIDField()
    author_name = models.TextField()
    comment_text = models.TextField()
    is_hidden = models.BooleanField(default=False)
    created_at = stamp()
    updated_at = stamp()

    class Meta:
        db_table = "content_comments"
        indexes = [models.Index(fields=["content_type", "content_id"])]


class UserBibleBookmark(UUIDModel):
    user_id = models.UUIDField()
    book = models.TextField()
    chapter = models.IntegerField()
    verse = models.IntegerField()
    note = text()
    created_at = stamp()

    class Meta:
        db_table = "user_bible_bookmarks"
        unique_together = [("user_id", "book", "chapter", "verse")]


class UserBibleHighlight(UUIDModel):
    user_id = models.UUIDField()
    book = models.TextField()
    chapter = models.IntegerField()
    verse = models.IntegerField()
    color_hex = models.TextField(default="#FEF08A")
    created_at = stamp()
    updated_at = stamp()

    class Meta:
        db_table = "user_bible_highlights"
        unique_together = [("user_id", "book", "chapter", "verse")]


class AppEcosystemConfig(Singleton):
    android_store_url = models.TextField(default="https://play.google.com/store/apps/details?id=org.eecc.tv")
    ios_store_url = models.TextField(default="https://apps.apple.com/app/eecc-tv/id000000000")
    share_web_base_url = models.TextField(default="https://eecc.tv/share/")
    support_email = text()
    updated_by = models.UUIDField(null=True)
    updated_at = stamp()

    class Meta:
        db_table = "app_ecosystem_config"


class TableAccess(models.Model):
    """Qui peut lire et remplir une table créée avec l'éditeur SQL."""
    name = models.TextField(primary_key=True)
    read = models.TextField(default="admin")
    write = models.TextField(default="admin")

    class Meta:
        db_table = "eecc_table_access"
