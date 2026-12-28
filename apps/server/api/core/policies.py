"""Les règles d'accès (les « RLS » de Supabase), table par table.

Lecture, modification, suppression : un filtre Q (quelles lignes), ou None (interdit).
Ajout : une question sur la nouvelle ligne.
"""
from dataclasses import dataclass, field

from django.db.models import Q

from core import models as m

ALL = Q()


def nobody(ctx, *_):
    return None


def nothing(ctx, row):
    return False


def everyone(ctx, *_):
    return ALL


def only(*roles):
    """Lignes ouvertes aux détenteurs d'un de ces rôles."""
    return lambda ctx, *_: ALL if ctx.has(*roles) else None


def may(*roles):
    return lambda ctx, row: ctx.has(*roles)


@dataclass
class Table:
    model: type
    read: object = nobody
    insert: object = nothing
    update: object = nobody
    delete: object = nobody
    hidden: set = field(default_factory=set)
    # Colonnes qu'un utilisateur ordinaire peut changer sur ses propres lignes.
    own_columns: tuple = ()
    # Table créée avec l'éditeur SQL.
    custom: bool = False


def public_content(model, *writers):
    return Table(model, read=everyone, insert=may(*writers), update=only(*writers), delete=only(*writers))


def published(model):
    """Contenu de l'application : tout le monde voit ce qui est publié, l'équipe voit tout."""
    def read(ctx):
        return ALL if ctx.has("editor", "producer") else Q(is_published=True)
    return Table(model, read=read, insert=may("editor", "producer"),
                 update=only("editor", "producer"), delete=only("editor", "producer"))


def mine(column="user_id"):
    def rows(ctx):
        return Q(**{column: ctx.user_id}) if ctx.user_id else None
    return rows


def mine_or(*roles, column="user_id"):
    def rows(ctx):
        if ctx.has(*roles):
            return ALL
        return Q(**{column: ctx.user_id}) if ctx.user_id else None
    return rows


def is_mine(ctx, row) -> bool:
    return bool(ctx.user_id) and row.user_id == ctx.user_id


def own_data(model):
    return Table(model, read=mine(), insert=is_mine, update=mine(), delete=mine(),
                 own_columns=("book", "chapter", "verse", "note", "color_hex", "created_at", "updated_at", "user_id",
                              "position_seconds", "duration_seconds", "completed", "device_name", "media_id"))


def comments_read(ctx):
    if ctx.has("admin"):
        return ALL
    shown = Q(is_hidden=False)
    return shown | Q(user_id=ctx.user_id) if ctx.user_id else shown


def media_read(ctx):
    return ALL if ctx.has("editor", "producer") else Q(status="ready")


TABLES = {
    "profiles": Table(
        m.Profile, read=mine_or("admin", "treasurer", column="id"), update=mine_or("admin", column="id"),
        delete=only("admin"), insert=may("admin"),
        hidden={"registration_otp_hash", "registration_otp_salt", "registration_otp_expires_at",
                "registration_otp_attempts"},
        own_columns=("display_name", "phone", "avatar_url", "locale")),
    "user_roles": Table(m.UserRole, read=mine_or("admin"), insert=may("admin"),
                        update=only("admin"), delete=only("admin")),
    "churches": public_content(m.Church, "producer"),
    "events": public_content(m.Event, "producer"),
    "sermons": published(m.Sermon),
    "media_assets": Table(m.MediaAsset, read=media_read, insert=may("editor", "producer"),
                          update=only("editor", "producer"), delete=only("editor", "producer")),
    "platform_replays": public_content(m.PlatformReplay, "editor", "producer"),
    "bible_books": Table(m.BibleBook, read=everyone),
    "bible_verses": Table(m.BibleVerse, read=everyone),
    "donations": Table(m.Donation, read=mine_or("treasurer", column="donor_id")),
    "treasury_settings": Table(
        m.TreasurySettings, read=only("treasurer"), insert=may("admin"), update=only("admin"),
        hidden={"admin_otp_hash", "admin_otp_salt", "admin_otp_expires_at", "admin_otp_attempts"}),
    # Jamais écrit directement : les fonctions de trésorerie s'en chargent.
    "withdrawal_requests": Table(
        m.WithdrawalRequest, read=only("treasurer"), hidden={"otp_hash", "otp_salt", "otp_attempts"}),
    "audit_logs": Table(m.AuditLog, read=only("treasurer")),
    "playback_progress": own_data(m.PlaybackProgress),
    "service_chapters": public_content(m.ServiceChapter, "editor", "producer"),
    "audio_summaries": published(m.AudioSummary),
    "short_videos": published(m.ShortVideo),
    "event_banners": published(m.EventBanner),
    "photo_albums": published(m.PhotoAlbum),
    "album_photos": published(m.AlbumPhoto),
    "studio_live": Table(m.StudioLive, read=everyone),
    "camera_router_sessions": Table(
        m.CameraRouterSession, read=lambda ctx: ALL if ctx.has("producer") else Q(is_active=True),
        hidden={"session_token_hash"}),
    # Comme chez Supabase : la régie lit la liste de ses caméras avec la seule clé d'application.
    "camera_router_devices": Table(m.CameraRouterDevice, read=everyone),
    "content_views": Table(
        m.ContentView, read=only("admin", "treasurer"),
        insert=lambda ctx, row: row.user_id is None or row.user_id == ctx.user_id),
    "content_comments": Table(
        m.ContentComment, read=comments_read, insert=is_mine, update=mine_or("admin"),
        delete=mine_or("admin"), own_columns=("comment_text",)),
    "user_bible_bookmarks": own_data(m.UserBibleBookmark),
    "user_bible_highlights": own_data(m.UserBibleHighlight),
    "app_ecosystem_config": Table(m.AppEcosystemConfig, read=everyone, insert=may("admin"),
                                  update=only("admin"), delete=only("admin")),
    "live_feed": Table(m.LiveFeed, read=everyone),
}
