"""/storage/v1 : les fichiers, rangés par bac. La lecture publique est servie par la
passerelle Rust ; Django reçoit les envois, qui exigent le secret de la régie."""
import mimetypes
import os
import time
import uuid
from datetime import datetime, timezone
from pathlib import Path

from django.conf import settings
from django.http import FileResponse

from core import gateway
from core.web import ApiError, body_object, identify, reply, studio_secret_ok

MB = 1024 * 1024
AUDIO = {".mp3", ".wav", ".m4a", ".aac", ".ogg", ".opus", ".flac"}
VIDEO = {".mp4", ".m4v", ".mov", ".mkv", ".webm"}
IMAGE = {".jpg", ".jpeg", ".png", ".webp", ".gif"}
# Jamais de page ni de script : un navigateur ne doit rien exécuter depuis ce serveur.
BUCKETS = {
    "live": (30 * MB, {".ts", ".m3u8", ".m4s", ".mp4"}),
    "podcasts": (500 * MB, AUDIO | VIDEO | IMAGE),
    "audio-summaries": (200 * MB, AUDIO | IMAGE),
    "short-videos": (600 * MB, VIDEO | IMAGE),
    "banners": (20 * MB, IMAGE),
    "photo-galleries": (30 * MB, IMAGE),
    "bible-audio": (50 * MB, {".wav", ".mp3", ".m4a"}),
    "documents": (50 * MB, {".pdf", ".docx", ".txt"}),
    "raw-media": (4096 * MB, AUDIO | VIDEO),
}
TYPES = {".ts": "video/mp2t", ".m3u8": "application/vnd.apple.mpegurl", ".m4s": "video/iso.segment",
         ".m4a": "audio/mp4", ".opus": "audio/ogg", ".mkv": "video/x-matroska"}
RESERVED = {"CON", "PRN", "AUX", "NUL", *(f"COM{i}" for i in range(10)), *(f"LPT{i}" for i in range(10))}


def fail(status: int, error: str, message: str) -> ApiError:
    return ApiError(status, {"statusCode": str(status), "error": error, "message": message})


def files_root() -> Path:
    return Path(settings.CONF["files_dir"])


def content_type(name: str) -> str:
    suffix = Path(name).suffix.lower()
    return TYPES.get(suffix) or mimetypes.types_map.get(suffix) or "application/octet-stream"


def safe_parts(path: str) -> list:
    """Un chemin qui ne peut ni sortir du bac ni tromper Windows."""
    parts = path.split("/")
    if len(path) > 300 or len(parts) > 8:
        raise fail(400, "InvalidKey", "Invalid key")
    for part in parts:
        if (not part or part.startswith(".") or part.endswith((".", " ")) or len(part) > 180
                or any(c in '<>:"\\|?*' or ord(c) < 32 for c in part)
                or part.split(".")[0].strip().upper() in RESERVED):
            raise fail(400, "InvalidKey", "Invalid key")
    return parts


def bucket_of(name: str) -> tuple:
    if name not in BUCKETS:
        raise fail(404, "Bucket not found", "Bucket not found")
    return BUCKETS[name]


def _writer(request) -> None:
    ctx = identify(request)
    if not (ctx.is_service or studio_secret_ok(request.META.get("HTTP_X_STUDIO_SECRET"))):
        raise fail(403, "Unauthorized", "new row violates row-level security policy")


def _replace(source: Path, target: Path) -> None:
    # Sous Windows, un fichier en cours de lecture peut refuser le remplacement un instant.
    for attempt in range(20):
        try:
            os.replace(source, target)
            return
        except PermissionError:
            if attempt == 19:
                raise
            time.sleep(0.05)


def _chunks(request):
    if request.content_type == "multipart/form-data":
        upload = next(iter(request.FILES.values()), None)
        if upload is None:
            raise fail(400, "InvalidRequest", "No file in request")
        yield from upload.chunks()
        return
    while True:
        chunk = request.read(256 * 1024)
        if not chunk:
            return
        yield chunk


def upload(request, bucket: str, path: str):
    _writer(request)
    limit, suffixes = bucket_of(bucket)
    parts = safe_parts(path)
    suffix = Path(parts[-1]).suffix.lower()
    if suffix not in suffixes:
        raise fail(415, "invalid_mime_type", f"mime type of {suffix or 'this file'} is not supported")
    declared = int(request.META.get("CONTENT_LENGTH") or 0)
    if declared > limit + MB:
        raise fail(413, "Payload too large", "The object exceeded the maximum allowed size")
    target = files_root().joinpath(bucket, *parts)
    upsert = request.method == "PUT" or request.META.get("HTTP_X_UPSERT", "").lower() == "true"
    if target.exists() and not upsert:
        raise fail(409, "Duplicate", "The resource already exists")
    target.parent.mkdir(parents=True, exist_ok=True)
    partial = target.with_name(f".part-{uuid.uuid4().hex}")
    size = 0
    try:
        with open(partial, "wb") as out:
            for chunk in _chunks(request):
                size += len(chunk)
                if size > limit:
                    raise fail(413, "Payload too large", "The object exceeded the maximum allowed size")
                out.write(chunk)
        # Un envoi coupé ne doit jamais remplacer un fichier entier.
        if not size or (declared and request.content_type != "multipart/form-data" and size != declared):
            raise fail(400, "InvalidRequest", "Incomplete upload")
        _replace(partial, target)
    finally:
        partial.unlink(missing_ok=True)
    if bucket == "live" and suffix in (".ts", ".m4s"):
        gateway.send("/live/segment", {"path": str(target), "name": "/".join(parts)})
    return reply({"Key": f"{bucket}/{'/'.join(parts)}", "Id": str(uuid.uuid4())})


def remove(request, bucket: str, path: str | None):
    _writer(request)
    bucket_of(bucket)
    if path is None:
        prefixes = body_object(request).get("prefixes")
        if not isinstance(prefixes, list) or len(prefixes) > 1000:
            raise fail(400, "InvalidRequest", "prefixes must be a list")
    else:
        prefixes = [path]
    removed = []
    for name in prefixes:
        target = files_root().joinpath(bucket, *safe_parts(str(name)))
        if target.is_file():
            target.unlink(missing_ok=True)
            removed.append({"name": str(name), "bucket_id": bucket})
    return reply(removed)


def listing(request, bucket: str):
    _writer(request)
    bucket_of(bucket)
    body = body_object(request)
    prefix = str(body.get("prefix") or "").strip("/")
    folder = files_root().joinpath(bucket, *(safe_parts(prefix) if prefix else []))
    try:
        limit, offset = min(int(body.get("limit") or 100), 1000), max(int(body.get("offset") or 0), 0)
    except (ValueError, TypeError) as error:
        raise fail(400, "InvalidRequest", "limit and offset must be numbers") from error
    entries = sorted((e for e in folder.iterdir() if not e.name.startswith(".")), key=lambda e: e.name) \
        if folder.is_dir() else []
    out = []
    for entry in entries[offset:offset + limit]:
        if entry.is_dir():
            out.append({"name": entry.name, "id": None, "metadata": None})
            continue
        stat = entry.stat()
        stamp = datetime.fromtimestamp(stat.st_mtime, timezone.utc).isoformat()
        out.append({"name": entry.name, "id": str(uuid.uuid5(uuid.NAMESPACE_URL, f"{bucket}/{prefix}/{entry.name}")),
                    "created_at": stamp, "updated_at": stamp,
                    "metadata": {"size": stat.st_size, "mimetype": content_type(entry.name)}})
    return reply(out)


def public(request, bucket: str, path: str):
    """Lecture directe, pour les essais : en service, la passerelle répond avant Django."""
    bucket_of(bucket)
    target = files_root().joinpath(bucket, *safe_parts(path))
    if not target.is_file():
        raise fail(404, "not_found", "Object not found")
    return FileResponse(open(target, "rb"), content_type=content_type(target.name))


def object_view(request, bucket: str, path: str | None = None):
    if request.method in ("POST", "PUT") and path:
        return upload(request, bucket, path)
    if request.method == "DELETE":
        return remove(request, bucket, path)
    raise fail(405, "method_not_allowed", "Method not allowed")
