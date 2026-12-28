"""/rest/v1/<table> : lire et écrire les tables, comme PostgREST."""
from django.db import transaction
from django.db.models import Q
from django.utils import timezone

from core import dynamic
from core import query as q
from core.web import Throttle, body_json, empty, identify, reply, rest_error

comments = Throttle(10, 60)
views = Throttle(120, 60)


def serialize(table, row, select: list, ctx) -> dict:
    fields = q.columns(table.model)
    out = {}
    for node in select:
        if node.name == "*" and node.children is None:
            for name in fields:
                if name not in table.hidden:
                    out[name] = getattr(row, name)
        elif node.children is None:
            q.column(table.model, table.hidden, node.name)
            out[node.alias] = getattr(row, node.name)
        else:
            out[node.alias] = _embed(table, row, node, ctx)
    return out


def _embed(table, row, node, ctx):
    """Ligne liée (une) ou lignes liées (plusieurs), avec les règles de leur propre table."""
    child = dynamic.table(node.name)
    if child is None:
        raise rest_error(400, "PGRST200", f"Could not find a relationship with '{node.name}'")
    allowed = child.read(ctx)
    for f in table.model._meta.concrete_fields:
        if f.is_relation and f.related_model is child.model:
            key = getattr(row, f.attname)
            if key is None or allowed is None:
                return None
            found = dynamic.objects(child.model).filter(allowed, pk=key).first()
            return serialize(child, found, node.children, ctx) if found else None
    for f in child.model._meta.concrete_fields:
        if f.is_relation and f.related_model is table.model:
            if allowed is None:
                return []
            rows = dynamic.objects(child.model).filter(allowed, **{f.attname: row.pk})[:1000]
            return [serialize(child, r, node.children, ctx) for r in rows]
    raise rest_error(400, "PGRST200",
                     f"Could not find a relationship between '{table.model._meta.db_table}' and '{node.name}'")


def _shaped(request, rows: list, status: int = 200):
    """Une liste, ou un seul objet quand l'application le demande."""
    if "application/vnd.pgrst.object+json" in request.META.get("HTTP_ACCEPT", ""):
        if len(rows) != 1:
            raise rest_error(406, "PGRST116", "JSON object requested, multiple (or no) rows returned",
                             f"The result contains {len(rows)} rows")
        return reply(rows[0], status)
    return reply(rows, status)


def _values(table, ctx, data: dict) -> dict:
    if not isinstance(data, dict):
        raise rest_error(400, "PGRST102", "Each row must be an object")
    fields = q.columns(table.model)
    values = {}
    for name, value in data.items():
        found = fields.get(name)
        if found is None or (name in table.hidden and not ctx.is_service):
            raise rest_error(400, "PGRST204", f"Could not find the '{str(name)[:60]}' column")
        values[name] = q.convert(found, value)
        if values[name] is None and not found.null:
            raise rest_error(400, "23502", f"null value in column \"{name}\" violates not-null constraint")
        if isinstance(values[name], str) and len(values[name]) > 200_000:
            raise rest_error(413, "too_large", f"Value too long for column {name}")
    return values


def _check_row(table, row) -> None:
    """Les contraintes que la base de Supabase posait."""
    name = table.model._meta.db_table
    if name in ("content_views", "content_comments") and row.content_type not in (
            "live", "podcast", "audio_summary", "sermon_text", "short_video", "replay"):
        raise rest_error(400, "23514", "invalid content_type")
    if name == "content_comments":
        row.comment_text = (row.comment_text or "").strip()[:2000]
        row.author_name = (row.author_name or "").strip()[:80]
        if not row.comment_text or not row.author_name:
            raise rest_error(400, "23514", "comment_text and author_name are required")


def _missing(table, values: dict) -> None:
    for f in table.model._meta.concrete_fields:
        if not f.primary_key and not f.null and not f.has_default() and not f.blank and f.attname not in values:
            raise rest_error(400, "23502", f"null value in column \"{f.attname}\" violates not-null constraint")


def _throttle(table, ctx) -> None:
    name = table.model._meta.db_table
    if ctx.is_service:
        return
    if name == "content_comments" and not comments.take(ctx.user_id or ctx.ip):
        raise rest_error(429, "too_many_requests", "Trop de commentaires, patientez une minute.")
    if name == "content_views" and not views.take(ctx.ip):
        raise rest_error(429, "too_many_requests", "Too many requests")


def _denied(table):
    name = table.model._meta.db_table
    return rest_error(403, "42501", f"new row violates row-level security policy for table \"{name}\"")


def _change(table, ctx, row, values: dict) -> None:
    """Applique des valeurs à une ligne existante que la personne a le droit de modifier."""
    if not ctx.has("admin") and table.own_columns:
        forbidden = [k for k, v in values.items() if k not in table.own_columns and getattr(row, k) != v]
        if forbidden:
            raise rest_error(403, "42501", f"permission denied for column {forbidden[0]}")
    changes = {k: v for k, v in values.items() if k != table.model._meta.pk.attname}
    for name, value in changes.items():
        setattr(row, name, value)
    if "updated_at" in q.columns(table.model):
        row.updated_at = timezone.now()
    # Changer de propriétaire reviendrait à écrire chez quelqu'un d'autre.
    if not ctx.has("admin") and "user_id" in values and row.user_id != ctx.user_id:
        raise _denied(table)
    _check_row(table, row)
    if table.custom:
        if "updated_at" in q.columns(table.model):
            changes["updated_at"] = row.updated_at
        if changes:
            table.model.objects.filter(pk=row.pk).update(**changes)
    else:
        row.save()
        dynamic.write_columns(table.model, row.pk, dynamic.split_values(table.model, changes)[1])


def _insert(table, ctx, request) -> list:
    body = body_json(request)
    rows = body if isinstance(body, list) else [body]
    if len(rows) > 500:
        raise rest_error(413, "too_large", "Too many rows")
    prefer = request.META.get("HTTP_PREFER", "")
    merge = "resolution=merge-duplicates" in prefer
    ignore = "resolution=ignore-duplicates" in prefer
    conflict = [c for c in (request.GET.get("on_conflict") or "").split(",") if c]
    if (merge or ignore) and not conflict:
        conflict = [table.model._meta.pk.attname]
    for name in conflict:
        q.column(table.model, table.hidden, name)
    written = []
    with transaction.atomic():
        for data in rows:
            values = _values(table, ctx, data)
            existing = None
            if (merge or ignore) and all(c in values for c in conflict):
                existing = dynamic.objects(table.model).filter(**{c: values[c] for c in conflict}).first()
            if existing is not None:
                if ignore:
                    continue
                allowed = table.update(ctx)
                if allowed is None or not table.model.objects.filter(allowed, pk=existing.pk).exists():
                    raise _denied(table)
                _change(table, ctx, existing, values)
                written.append(existing)
                continue
            base, extra = dynamic.split_values(table.model, values)
            row = table.model(**base)
            # Le droit d'abord : un intrus n'apprend pas quelles colonnes existent.
            if not table.insert(ctx, row):
                raise _denied(table)
            if table.custom:
                # La base décide de ce qui manque : elle a ses valeurs par défaut.
                written.append(dynamic.insert(table.model, values))
                continue
            _missing(table, values)
            _throttle(table, ctx)
            _check_row(table, row)
            row.save(force_insert=True)
            if table.model.__dict__.get("_eecc_extra"):
                dynamic.write_columns(table.model, row.pk, extra)
                row = dynamic.objects(table.model).get(pk=row.pk)
            written.append(row)
    return written


def view(request, table_name: str):
    ctx = identify(request)
    table = dynamic.table(table_name)
    if table is None:
        raise rest_error(404, "PGRST205", f"Could not find the table 'public.{table_name}'")
    prefer = request.META.get("HTTP_PREFER", "")
    represent = "return=representation" in prefer
    method = request.method

    if method in ("GET", "HEAD"):
        parsed = q.parse(table.model, table.hidden, request.GET)
        allowed = table.read(ctx)
        rows = []
        if allowed is not None:
            found = dynamic.objects(table.model).filter(allowed & parsed.filters)
            found = found.order_by(*parsed.order) if parsed.order else found.order_by("pk")
            rows = [serialize(table, r, parsed.select, ctx)
                    for r in found[parsed.offset:parsed.offset + parsed.limit]]
        return _shaped(request, rows)

    if method == "POST":
        written = _insert(table, ctx, request)
        if not represent:
            return empty(201)
        select = q.parse_select(request.GET.get("select", "*"))
        return _shaped(request, [serialize(table, r, select, ctx) for r in written], 201)

    if method in ("PATCH", "DELETE"):
        parsed = q.parse(table.model, table.hidden, request.GET)
        if not parsed.filtered and not ctx.is_service:
            raise rest_error(400, "21000", f"{method} requires a filter")
        allowed = (table.update if method == "PATCH" else table.delete)(ctx)
        shown = []
        with transaction.atomic():
            rows = [] if allowed is None else list(
                dynamic.objects(table.model).filter(Q(allowed) & parsed.filters)[:1000])
            if method == "PATCH":
                values = _values(table, ctx, body_json(request))
                for row in rows:
                    _change(table, ctx, row, values)
                if table.custom or table.model.__dict__.get("_eecc_extra"):
                    keys = [row.pk for row in rows]
                    rows = list(dynamic.objects(table.model).filter(pk__in=keys))
                shown = [serialize(table, r, parsed.select, ctx) for r in rows]
            else:
                shown = [serialize(table, r, parsed.select, ctx) for r in rows]
                for row in rows:
                    row.delete()
        return _shaped(request, shown) if represent else empty()

    raise rest_error(405, "method_not_allowed", "Method not allowed")
