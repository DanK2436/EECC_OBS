"""Reprend les données d'un projet Supabase. Lecture seule là-bas ; rien n'y est modifié."""
import json
import urllib.parse
import urllib.request

from django.db import transaction

from core import config
from core import models as m
from core import query as q
from core.policies import TABLES
from core.storage import BUCKETS, files_root, safe_parts
from core.web import ApiError

# Dans cet ordre : une ligne liée doit trouver celle qu'elle désigne.
ORDER = ("profiles", "user_roles", "churches", "events", "sermons", "media_assets", "platform_replays",
         "bible_books", "bible_verses", "donations", "treasury_settings", "withdrawal_requests", "audit_logs",
         "playback_progress", "service_chapters", "audio_summaries", "short_videos", "event_banners",
         "photo_albums", "album_photos", "studio_live", "content_views", "content_comments",
         "user_bible_bookmarks", "user_bible_highlights", "app_ecosystem_config")


class Source:
    def __init__(self, url: str, service_key: str):
        if not url.startswith("https://"):
            raise SystemExit("L'adresse doit commencer par https://")
        self.url = url.rstrip("/")
        self.headers = {"apikey": service_key, "Authorization": f"Bearer {service_key}",
                        "User-Agent": "eecc-server", "Content-Type": "application/json"}

    def request(self, path: str, body=None):
        data = None if body is None else json.dumps(body).encode()
        return urllib.request.urlopen(urllib.request.Request(self.url + path, data=data, headers=self.headers),
                                      timeout=60)

    def json(self, path: str, body=None):
        with self.request(path, body) as response:
            return json.loads(response.read())


def accounts(source: Source) -> int:
    """Les mots de passe ne sortent pas de Supabase : ils seront confirmés à la première connexion."""
    count, page = 0, 1
    while True:
        users = source.json(f"/auth/v1/admin/users?page={page}&per_page=200").get("users") or []
        for user in users:
            email = (user.get("email") or "").strip().lower()
            if not email or m.AuthUser.objects.filter(email=email).exists():
                continue
            m.AuthUser.objects.create(id=user["id"], email=email, legacy=True, password="",
                                      user_metadata=user.get("user_metadata") or {})
            count += 1
        if len(users) < 200:
            return count
        page += 1


def rows(source: Source, table: str, say) -> int:
    model = TABLES[table].model
    fields = q.columns(model)
    offset, count = 0, 0
    while True:
        try:
            batch = source.json(f"/rest/v1/{table}?select=*&limit=1000&offset={offset}")
        except OSError as error:
            say(f"  {table} : illisible ({error})")
            return count
        items = []
        for row in batch:
            values = {}
            try:
                for name, value in row.items():
                    if name in fields and (value is not None or fields[name].null):
                        values[name] = q.convert(fields[name], value) if value is not None else None
            except ApiError as error:
                # Une ligne abîmée ne doit pas arrêter toute la reprise : elle est signalée.
                say(f"  {table} : ligne {row.get('id')} ignorée ({error.body.get('message')})")
                continue
            items.append(model(**values))
        with transaction.atomic():
            # Sans déclencheurs : les dates et les compteurs restent ceux d'origine.
            if table in ("profiles", "user_roles"):
                for item in items:
                    model.objects.filter(pk=item.pk).delete()
                    if table == "user_roles":
                        model.objects.filter(user_id=item.user_id, role=item.role).delete()
            model.objects.bulk_create(items, ignore_conflicts=True)
            if table in ("studio_live", "treasury_settings", "app_ecosystem_config"):
                for item in items:
                    model.objects.filter(pk=item.pk).update(**{
                        n: getattr(item, n) for n in fields if n != "id"})
        count += len(items)
        # Le décalage suit ce qui a été lu, y compris les lignes ignorées.
        if len(batch) < 1000:
            return count
        offset += 1000


def bucket_files(source: Source, bucket: str, prefix: str, say) -> int:
    count, offset = 0, 0
    while True:
        try:
            entries = source.json(f"/storage/v1/object/list/{bucket}",
                                  {"prefix": prefix, "limit": 100, "offset": offset})
        except OSError:
            return count
        for entry in entries:
            name = f"{prefix}/{entry['name']}" if prefix else entry["name"]
            if entry.get("id") is None:
                count += bucket_files(source, bucket, name, say)
                continue
            try:
                target = files_root().joinpath(bucket, *safe_parts(name))
                if target.exists():
                    continue
                target.parent.mkdir(parents=True, exist_ok=True)
                partial = target.with_name(".part-import")
                with source.request(f"/storage/v1/object/{bucket}/{urllib.parse.quote(name)}") as response, \
                        open(partial, "wb") as out:
                    while chunk := response.read(1024 * 1024):
                        out.write(chunk)
                partial.replace(target)
                count += 1
            except Exception as error:  # un fichier manquant ne doit pas arrêter la reprise
                say(f"  {bucket}/{name} : {error}")
        if len(entries) < 100:
            return count
        offset += 100


def move_addresses(old: str, new: str) -> int:
    """Les liens enregistrés pointent désormais vers ce serveur."""
    changed = 0
    for name in ("sermons", "media_assets", "platform_replays", "audio_summaries", "short_videos",
                 "event_banners", "photo_albums", "album_photos", "events", "profiles", "studio_live"):
        model = TABLES[name].model
        texts = [f.attname for f in model._meta.concrete_fields if f.get_internal_type() == "TextField"]
        for row in model.objects.all().iterator():
            updates = {f: getattr(row, f).replace(old, new) for f in texts
                       if isinstance(getattr(row, f), str) and old in getattr(row, f)}
            if updates:
                model.objects.filter(pk=row.pk).update(**updates)
                changed += 1
    return changed


def run(url: str, service_key: str, anon_key: str, say, with_files: bool = True) -> None:
    source = Source(url, service_key)
    say(f"Comptes : {accounts(source)}")
    for table in ORDER:
        say(f"{table} : {rows(source, table, say)}")
    if with_files:
        for bucket in BUCKETS:
            if bucket != "live":
                say(f"Fichiers {bucket} : {bucket_files(source, bucket, '', say)}")
    conf = config.load()
    say(f"Liens réécrits : {move_addresses(source.url, conf['public_url'].rstrip('/'))}")
    if anon_key:
        conf["legacy_supabase_url"], conf["legacy_supabase_key"] = source.url, anon_key
        config.write_json(config.data_dir() / "config.json", conf)
        say("Les anciens mots de passe seront confirmés chez Supabase à la première connexion.")
