"""Les tables et les colonnes créées avec l'éditeur SQL, rendues accessibles par /rest/v1
sans redémarrer : la structure de la base est relue dès qu'elle change."""
import re
import threading

from django.apps import apps
from django.apps.registry import Apps
from django.db import connection, models
from django.db.models.expressions import RawSQL

from core.policies import ALL, TABLES, Table, everyone, only

NAME = re.compile(r"^[A-Za-z][A-Za-z0-9_]*$")
# Qui lit et qui ajoute, pour une table créée ici. Par défaut : les administrateurs seuls.
READ = {"admin": only("admin"), "members": lambda ctx, *_: ALL if ctx.user_id or ctx.is_service else None,
        "everyone": everyone}
WRITE = {"admin": lambda ctx, row: ctx.has("admin"), "members": lambda ctx, row: bool(ctx.user_id) or ctx.is_service}

_lock = threading.Lock()
_state = {"version": None, "custom": {}}


def usable(name: str) -> bool:
    """Un nom que Django peut porter sans confusion."""
    return bool(NAME.match(name)) and "__" not in name and not name.endswith("_") and name != "pk" \
        and not hasattr(models.Model, name)


def field_for(declared: str):
    kind = (declared or "").upper()
    for words, found in (
        (("BOOL",), models.BooleanField), (("INT",), models.BigIntegerField),
        (("UUID", "CHAR(32)"), models.UUIDField), (("JSON",), models.JSONField),
        (("TIMESTAMP", "DATETIME"), models.DateTimeField), (("DATE",), models.DateField),
        (("REAL", "FLOA", "DOUB", "DECIMAL", "NUMERIC"), models.FloatField),
    ):
        if any(word in kind for word in words):
            return found
    return models.TextField


def _columns(cursor, table: str) -> list:
    cursor.execute(f"PRAGMA table_info({connection.ops.quote_name(table)})")
    return cursor.fetchall()


def _build(registry, table: str, info: list, create_sql: str):
    keys = [c for c in info if c[5]]
    key = keys[0][1] if len(keys) == 1 and usable(keys[0][1]) else None
    if key is None and "WITHOUT ROWID" in (create_sql or "").upper():
        return None
    attributes = {"__module__": __name__}
    for _, name, declared, required, _default, _pk in info:
        if not usable(name):
            continue
        kind = field_for(declared)
        if name == key:
            if (declared or "").upper() == "INTEGER":
                kind = models.BigAutoField
            attributes[name] = kind(primary_key=True, db_column=name)
        else:
            attributes[name] = kind(null=not required, blank=True, db_column=name)
    if key is None:
        attributes["rowid"] = models.BigAutoField(primary_key=True, db_column="rowid")
    attributes["Meta"] = type("Meta", (), {"apps": registry, "app_label": "eecc_custom", "db_table": table,
                                          "managed": False})
    return type(f"Custom_{table}", (models.Model,), attributes)


def _refresh() -> None:
    with connection.cursor() as cursor:
        cursor.execute("PRAGMA schema_version")
        version = (str(connection.settings_dict["NAME"]), cursor.fetchone()[0])
        if version == _state["version"]:
            return
        with _lock:
            cursor.execute("SELECT name, sql FROM sqlite_master WHERE type = 'table'")
            tables = dict(cursor.fetchall())
            # Colonnes ajoutées aux tables du serveur.
            for name, table in TABLES.items():
                model = table.model
                known = {f.column for f in model._meta.concrete_fields}
                extra = {}
                for _, column, declared, *_ in _columns(cursor, model._meta.db_table):
                    if column not in known and usable(column):
                        field = field_for(declared)(null=True, blank=True)
                        field.set_attributes_from_name(column)
                        extra[column] = field
                model._eecc_extra = extra
            own = {model._meta.db_table for model in apps.get_app_config("core").get_models()}
            registry, custom = Apps(), {}
            for name, create_sql in tables.items():
                if name in own or name in TABLES or not usable(name) \
                        or name.startswith(("auth_", "django_", "sqlite_", "eecc_")):
                    continue
                model = _build(registry, name, _columns(cursor, name), create_sql)
                if model is not None:
                    custom[name] = model
            _state["custom"], _state["version"] = custom, version


def access() -> dict:
    from core.models import TableAccess
    return {a.name: (a.read, a.write) for a in TableAccess.objects.all()}


def custom_names() -> list:
    _refresh()
    return sorted(_state["custom"])


def table(name: str) -> Table | None:
    """La table demandée, avec ses règles : du serveur, ou créée avec l'éditeur SQL."""
    _refresh()
    if name in TABLES:
        return TABLES[name]
    model = _state["custom"].get(name)
    if model is None:
        return None
    from core.models import TableAccess
    chosen = TableAccess.objects.filter(name=name).first()
    read, write = (chosen.read, chosen.write) if chosen else ("admin", "admin")
    admins = only("admin")
    return Table(model, read=READ.get(read, admins), insert=WRITE.get(write, WRITE["admin"]),
                 update=admins, delete=admins, custom=True)


def objects(model):
    """Les lignes du modèle, avec les colonnes ajoutées depuis l'éditeur SQL."""
    extra = model.__dict__.get("_eecc_extra")
    if not extra:
        return model.objects.all()
    quote = connection.ops.quote_name
    return model.objects.annotate(**{
        name: RawSQL(f"{quote(model._meta.db_table)}.{quote(name)}", (), output_field=type(field)(null=True))
        for name, field in extra.items()})


def split_values(model, values: dict) -> tuple:
    extra = model.__dict__.get("_eecc_extra") or {}
    return ({k: v for k, v in values.items() if k not in extra}, {k: v for k, v in values.items() if k in extra})


def write_columns(model, key, values: dict) -> None:
    """Les colonnes ajoutées s'écrivent à part : le modèle du serveur ne les connaît pas."""
    if not values:
        return
    extra = model._eecc_extra
    quote = connection.ops.quote_name
    pk = model._meta.pk
    changes = ", ".join(f"{quote(name)} = %s" for name in values)
    params = [extra[name].get_db_prep_save(value, connection) for name, value in values.items()]
    with connection.cursor() as cursor:
        cursor.execute(f"UPDATE {quote(model._meta.db_table)} SET {changes} WHERE {quote(pk.column)} = %s",
                       [*params, pk.get_db_prep_value(key, connection)])


def insert(model, values: dict):
    """Une ligne dans une table créée ici : seules les colonnes reçues sont nommées, pour que
    les valeurs par défaut de la base s'appliquent aux autres."""
    fields = {f.attname: f for f in model._meta.concrete_fields}
    quote = connection.ops.quote_name
    pk = model._meta.pk
    sql = f"INSERT INTO {quote(model._meta.db_table)} "
    if values:
        columns = ", ".join(quote(fields[n].column) for n in values)
        sql += f"({columns}) VALUES ({', '.join(['%s'] * len(values))})"
    else:
        sql += "DEFAULT VALUES"
    sql += f" RETURNING {quote(pk.column)}"
    params = [fields[n].get_db_prep_save(v, connection) for n, v in values.items()]
    with connection.cursor() as cursor:
        cursor.execute(sql, params)
        key = cursor.fetchone()[0]
    return model.objects.get(pk=key)
