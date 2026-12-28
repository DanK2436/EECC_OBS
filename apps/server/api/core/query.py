"""Ce que les applications écrivent dans l'adresse : colonnes, filtres, ordre.

Sous-ensemble de PostgREST. Rien de ce texte n'arrive tel quel dans une requête : les noms
sont comparés à ceux des modèles, les valeurs partent à part (ORM de Django).
"""
import ipaddress
import re
from dataclasses import dataclass, field
from urllib.parse import urlsplit

from django.conf import settings
from django.core.exceptions import ValidationError
from django.db import models
from django.db.models import F, Q

from core.web import rest_error

NAME = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*$")
OWN_FILES = "/storage/v1/object/public/"


def is_local_host(host: str) -> bool:
    """Une adresse qui ne désigne quelque chose que sur ce PC ou ce réseau."""
    try:
        found = ipaddress.ip_address(host)
    except ValueError:
        return "." not in host or host.endswith((".local", ".lan"))
    return found.is_private or found.is_loopback or found.is_link_local


def rebase(url: str) -> str:
    """Un lien vers nos fichiers écrit avec une adresse du réseau local (la régie) prend
    l'adresse du serveur, la seule que tous les téléphones connaissent."""
    if OWN_FILES not in url:
        return url
    try:
        parts = urlsplit(url)
    except ValueError:
        return url
    if parts.scheme not in ("http", "https") or not parts.path.startswith(OWN_FILES) \
            or not is_local_host(parts.hostname or ""):
        return url
    return settings.CONF["public_url"].rstrip("/") + parts.path + (f"?{parts.query}" if parts.query else "")
RESERVED = {"select", "order", "limit", "offset", "on_conflict", "columns", "apikey"}
SIGNS = {"eq": "exact", "neq": "exact", "gt": "gt", "gte": "gte", "lt": "lt", "lte": "lte",
         "like": "regex", "ilike": "iregex", "in": "in", "is": "exact"}


@dataclass
class Node:
    name: str
    alias: str
    children: list | None = None
    inner: bool = False


def _split(text: str) -> list:
    """Découpe aux virgules de premier niveau."""
    parts, depth, quoted, current = [], 0, False, ""
    for char in text:
        if char == '"':
            quoted = not quoted
        elif not quoted and char == "(":
            depth += 1
        elif not quoted and char == ")":
            depth -= 1
        if char == "," and depth == 0 and not quoted:
            parts.append(current)
            current = ""
        else:
            current += char
    if depth or quoted:
        raise rest_error(400, "PGRST100", "failed to parse select parameter")
    parts.append(current)
    return [p for p in parts if p != ""]


def parse_select(text: str, depth: int = 0) -> list:
    """« id, sermons(speaker), audio_url:podcast_url, boutique:profiles!inner(name) »"""
    if depth > 4:
        raise rest_error(400, "PGRST100", "select is nested too deeply")
    nodes = []
    for part in _split(re.sub(r"\s", "", text or "*") or "*"):
        head, opening, rest = part.partition("(")
        alias, colon, name = head.partition(":")
        if not colon:
            name = alias
        name, _, hint = name.partition("!")
        if not colon:
            alias = name
        if name == "*" and not opening:
            nodes.append(Node("*", "*"))
            continue
        if not NAME.match(name) or not NAME.match(alias) or (opening and not rest.endswith(")")):
            raise rest_error(400, "PGRST100", "failed to parse select parameter")
        children = parse_select(rest[:-1], depth + 1) if opening else None
        nodes.append(Node(name, alias, children, hint == "inner"))
    return nodes or [Node("*", "*")]


def columns(model) -> dict:
    """Nom de colonne → champ (« event_id » et non « event »), colonnes ajoutées comprises."""
    found = {f.attname: f for f in model._meta.concrete_fields}
    found.update(model.__dict__.get("_eecc_extra") or {})
    return found


def column(model, hidden: set, name: str):
    found = columns(model).get(name)
    if found is None or name in hidden:
        raise rest_error(400, "42703", f"column {model._meta.db_table}.{name} does not exist")
    return found


def convert(found, value):
    """Texte de l'adresse ou valeur JSON → valeur du champ, avec un refus clair."""
    target = found.target_field if found.is_relation else found
    if value is None:
        return None
    if isinstance(target, models.JSONField):
        return value
    if isinstance(target, models.BooleanField):
        if isinstance(value, bool):
            return value
        if str(value).lower() in ("true", "t", "1"):
            return True
        if str(value).lower() in ("false", "f", "0"):
            return False
        raise rest_error(400, "22P02", f"invalid input syntax for type boolean: \"{str(value)[:40]}\"")
    if isinstance(value, (dict, list)):
        raise rest_error(400, "22P02", f"invalid value for column {found.attname}")
    try:
        result = target.to_python(value)
    except (ValidationError, ValueError, TypeError, ArithmeticError) as error:
        raise rest_error(400, "22P02", f"invalid input syntax for column {found.attname}") from error
    if isinstance(target, (models.IntegerField, models.AutoField)) and abs(result) > 2**63 - 1:
        raise rest_error(400, "22003", "integer out of range")
    if isinstance(target, models.DateTimeField) and result.tzinfo is None:
        from django.utils import timezone
        result = timezone.make_aware(result, timezone.get_current_timezone())
    if isinstance(result, str):
        result = rebase(result)
    return result


def _list(text: str) -> list:
    if not (text.startswith("(") and text.endswith(")")):
        raise rest_error(400, "PGRST100", "failed to parse filter")
    out = []
    for part in _split(text[1:-1]):
        if len(part) >= 2 and part[0] == '"' and part[-1] == '"':
            part = part[1:-1].replace('\\"', '"').replace("\\\\", "\\")
        out.append(part)
    if len(out) > 500:
        raise rest_error(400, "PGRST100", "too many values")
    return out


def _pattern(value: str) -> str:
    if len(value) > 200:
        raise rest_error(400, "PGRST100", "pattern too long")
    pieces = re.split(r"([%*_])", value)
    return "^" + "".join(".*" if p in ("%", "*") else "." if p == "_" else re.escape(p) for p in pieces) + "$"


def condition(model, hidden: set, name: str, expression: str) -> Q:
    found = column(model, hidden, name)
    negate = expression.startswith("not.")
    if negate:
        expression = expression[4:]
    sign, dot, value = expression.partition(".")
    if not dot or sign not in SIGNS:
        raise rest_error(400, "PGRST100", f"unknown filter on {name}")
    attname = found.attname
    if sign == "is":
        if value == "null":
            result = Q(**{f"{attname}__isnull": True})
        elif value in ("true", "false"):
            result = Q(**{attname: value == "true"})
        else:
            raise rest_error(400, "PGRST100", "is accepts null, true or false")
    elif sign == "in":
        result = Q(**{f"{attname}__in": [convert(found, v) for v in _list(value)]})
    elif sign in ("like", "ilike"):
        result = Q(**{f"{attname}__{SIGNS[sign]}": _pattern(value)})
    else:
        result = Q(**{f"{attname}__{SIGNS[sign]}": convert(found, value)})
    if sign == "neq":
        negate = not negate
    return ~result if negate else result


@dataclass
class Query:
    filters: Q = field(default_factory=Q)
    filtered: bool = False
    select: list = field(default_factory=list)
    order: list = field(default_factory=list)
    limit: int = 1000
    offset: int = 0


def parse(model, hidden: set, params) -> Query:
    query = Query(select=parse_select(params.get("select", "*")))
    for name in params.keys():
        if name in RESERVED:
            continue
        for expression in params.getlist(name):
            query.filters &= condition(model, hidden, name, expression)
            query.filtered = True
    for part in (params.get("order") or "").split(","):
        if not part:
            continue
        name, *options = part.split(".")
        attname = column(model, hidden, name).attname
        descending = "desc" in options
        # Comme PostgreSQL : les vides d'abord en ordre décroissant, à la fin sinon.
        first = "nullsfirst" in options or (descending and "nullslast" not in options)
        expression = F(attname)
        where = {"nulls_first": True} if first else {"nulls_last": True}
        query.order.append(expression.desc(**where) if descending else expression.asc(**where))
    try:
        query.limit = max(0, min(int(params.get("limit", 1000)), 1000))
        query.offset = max(0, int(params.get("offset", 0)))
    except ValueError as error:
        raise rest_error(400, "PGRST100", "limit and offset must be numbers") from error
    return query
