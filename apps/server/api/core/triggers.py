"""Ce que faisaient les déclencheurs de Supabase : fil d'annonces du direct, compteurs,
messages en temps réel."""
import logging
from datetime import timedelta

from django.db import transaction
from django.db.models.signals import post_delete, post_save, pre_save
from django.dispatch import receiver
from django.utils import timezone

from core import gateway
from core.models import (AlbumPhoto, AudioSummary, ContentComment, Event, EventBanner, LiveFeed,
                         PhotoAlbum, PlatformReplay, Sermon, ShortVideo, StudioLive)

log = logging.getLogger("eecc")

# Au-delà, la régie est considérée coupée.
LIVE_STALE = timedelta(seconds=45)


def live_is_on(row: StudioLive | None) -> bool:
    return bool(row and row.is_live and row.playback_url and row.updated_at > timezone.now() - LIVE_STALE)


def live_now() -> bool:
    return live_is_on(StudioLive.objects.filter(pk=1).first())


@receiver(pre_save, sender=StudioLive)
def remember_live(sender, instance, **_):
    old = StudioLive.objects.filter(pk=instance.pk).first()
    instance._was_live = bool(old and old.is_live)
    instance._was_on = live_is_on(old)


@receiver(post_save, sender=StudioLive)
def live_changed(sender, instance, **_):
    was_on, was_live = getattr(instance, "_was_on", False), getattr(instance, "_was_live", False)
    if instance.is_live and instance.playback_url and not was_on:
        last = LiveFeed.objects.filter(kind__in=("live_started", "live_ended")).order_by("-id").first()
        now = timezone.now()
        # Une reprise après une petite coupure ne sonne pas deux fois.
        if (last is None or (last.kind == "live_ended" and last.created_at < now - timedelta(minutes=15))
                or last.created_at < now - timedelta(hours=4)):
            LiveFeed.objects.create(kind="live_started", title=(instance.title or "Culte en direct")[:180],
                                    body=(instance.speaker or "")[:120])
        LiveFeed.objects.filter(created_at__lt=now - timedelta(days=7)).delete()
    elif was_live and not instance.is_live:
        LiveFeed.objects.create(kind="live_ended")


@receiver(post_save, sender=ContentComment)
def comment_on_live(sender, instance, created, **_):
    if created and instance.content_type == "live" and not instance.is_hidden and live_now():
        LiveFeed.objects.create(kind="message", title=instance.author_name[:80], body=instance.comment_text[:200])


@receiver(post_save, sender=AlbumPhoto)
def photo_added(sender, instance, created, **_):
    _count_photos(instance.album_id)
    if created and instance.is_published and live_now():
        album = PhotoAlbum.objects.filter(pk=instance.album_id).first()
        LiveFeed.objects.create(kind="image", title=(album.title if album else "")[:120],
                                body=(instance.caption or "")[:200])


@receiver(post_delete, sender=AlbumPhoto)
def photo_removed(sender, instance, **_):
    _count_photos(instance.album_id)


def _count_photos(album_id) -> None:
    PhotoAlbum.objects.filter(pk=album_id).update(
        photo_count=AlbumPhoto.objects.filter(album_id=album_id).count(), updated_at=timezone.now())


# --- Temps réel ---------------------------------------------------------------------
# Ces tables sont lisibles par tous ; on n'envoie que l'identifiant, sauf pour le direct et
# son fil d'annonces, dont les applications lisent la ligne.
FULL_ROW = (StudioLive, LiveFeed)
ID_ONLY = (Sermon, ShortVideo, PhotoAlbum, AlbumPhoto, AudioSummary, EventBanner, Event, PlatformReplay)


def _row(instance) -> dict:
    if isinstance(instance, FULL_ROW):
        return {f.attname: getattr(instance, f.attname) for f in instance._meta.concrete_fields}
    return {"id": instance.pk}


def _publish(instance, kind: str) -> None:
    table = instance._meta.db_table
    row = _row(instance)
    change = {"schema": "public", "table": table, "type": kind,
              "record": {} if kind == "DELETE" else row,
              "old_record": {"id": instance.pk} if kind != "INSERT" else {},
              "commit_timestamp": timezone.now().isoformat()}
    transaction.on_commit(lambda: gateway.send("/publish", change))


def _saved(sender, instance, created, **_):
    _publish(instance, "INSERT" if created else "UPDATE")


def _deleted(sender, instance, **_):
    _publish(instance, "DELETE")


for _model in FULL_ROW + ID_ONLY:
    post_save.connect(_saved, sender=_model, dispatch_uid=f"rt-save-{_model.__name__}")
    post_delete.connect(_deleted, sender=_model, dispatch_uid=f"rt-del-{_model.__name__}")
