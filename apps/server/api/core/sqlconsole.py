"""L'éditeur SQL de la console, comme celui de Supabase, sur la base du serveur.

Avant d'enregistrer une écriture, une copie de la base est faite. Ce qui supprime ou
remplace des données est d'abord essayé puis annulé, et la console demande confirmation.
"""
import math
import re
import sqlite3
import time
import uuid
from datetime import datetime, timezone
from pathlib import Path

from django.conf import settings

from core import backup
from core.policies import TABLES
from core.web import ApiError

MAX_ROWS = 1000
MAX_STATEMENTS = 200
MAX_LENGTH = 200_000
TIME_LIMIT = 30
# Les PRAGMA qui renseignent. Les autres changent le comportement de la base.
PRAGMAS = {"table_info", "table_xinfo", "table_list", "index_list", "index_info", "index_xinfo",
           "foreign_key_list", "foreign_key_check", "integrity_check", "quick_check", "database_list",
           "page_count", "page_size", "freelist_count", "schema_version", "data_version"}
# Attacher une autre base écrirait n'importe où sur les disques ; les transactions sont les nôtres.
FORBIDDEN = {sqlite3.SQLITE_ATTACH, sqlite3.SQLITE_DETACH, sqlite3.SQLITE_TRANSACTION, sqlite3.SQLITE_SAVEPOINT}
DATA = {sqlite3.SQLITE_DELETE: "supprime des lignes de", sqlite3.SQLITE_UPDATE: "modifie des lignes de"}


def fail(message: str, status: int = 400) -> ApiError:
    return ApiError(status, {"error": message, "error_code": "sql"})


def gen_random_uuid() -> str:
    return uuid.uuid4().hex


def now() -> str:
    return datetime.now(timezone.utc).strftime("%Y-%m-%d %H:%M:%S.%f")


def add_functions(connection) -> None:
    """Les fonctions que les tables créées ici peuvent nommer comme valeurs par défaut."""
    connection.create_function("gen_random_uuid", 0, gen_random_uuid)
    connection.create_function("now", 0, now)


def split(text: str) -> list:
    """Une instruction par élément. SQLite dit lui-même où chacune se termine."""
    def meaningful(part: str) -> bool:
        return bool(re.sub(r"--[^\n]*|/\*.*?\*/", "", part, flags=re.S).strip(" \t\r\n;"))

    statements, current = [], ""
    for part in text.split(";"):
        current += part + ";"
        if sqlite3.complete_statement(current):
            if meaningful(current):
                statements.append(current.strip())
            current = ""
    if meaningful(current):
        statements.append(current.strip())
    return statements


def _open(read_only: bool):
    path = Path(settings.DATABASES["default"]["NAME"]).resolve()
    target = path.as_uri() + ("?mode=ro" if read_only else "?mode=rw")
    connection = sqlite3.connect(target, uri=True, timeout=20, isolation_level=None)
    add_functions(connection)
    connection.execute("PRAGMA foreign_keys=ON")
    return connection


def _value(value):
    if isinstance(value, bytes):
        return f"<{len(value)} octets>"
    if isinstance(value, float) and not math.isfinite(value):
        return str(value)
    return value


def _execute(connection, statements: list, seen: list) -> list:
    def authorize(action, first, second, database, source):
        if action in FORBIDDEN or (action == sqlite3.SQLITE_PRAGMA and str(first).lower() not in PRAGMAS):
            return sqlite3.SQLITE_DENY
        seen.append((action, first, second))
        return sqlite3.SQLITE_OK

    deadline = time.monotonic() + TIME_LIMIT
    connection.set_progress_handler(lambda: time.monotonic() > deadline, 10_000)
    connection.set_authorizer(authorize)
    results = []
    try:
        for statement in statements:
            cursor = connection.execute(statement)
            if cursor.description:
                rows = cursor.fetchmany(MAX_ROWS + 1)
                results.append({"columns": [c[0] for c in cursor.description],
                                "rows": [[_value(v) for v in row] for row in rows[:MAX_ROWS]],
                                "truncated": len(rows) > MAX_ROWS, "affected": None})
            else:
                results.append({"columns": [], "rows": [], "truncated": False,
                                "affected": cursor.rowcount if cursor.rowcount >= 0 else None})
    finally:
        connection.set_authorizer(None)
        connection.set_progress_handler(None, 0)
    return results


def dangers(statements: list, seen: list) -> list:
    """Ce qui fait perdre ou remplace quelque chose, dit en clair."""
    dropped = {first for action, first, _ in seen if action == sqlite3.SQLITE_DROP_TABLE}
    altered = {second for action, _, second in seen if action == sqlite3.SQLITE_ALTER_TABLE}
    found = []

    def warn(sentence: str, table: str):
        if table and not table.startswith("sqlite_"):
            used = " (utilisée par les applications)" if table in TABLES or table.startswith("auth_") else ""
            text = f"{sentence} « {table} »{used}"
            if text not in found:
                found.append(text)

    for table in sorted(dropped):
        warn("supprime la table", table)
    for table in sorted(altered):
        warn("change la structure de", table)
    for action, first, _ in seen:
        if action in DATA and first not in dropped and first not in altered:
            warn(DATA[action], first)
    if any(re.search(r"\b(or\s+replace|replace\s+into)\b", s, re.I) for s in statements):
        found.append("remplace des lignes existantes")
    return found


def run(query: str, confirmed: bool) -> dict:
    if not isinstance(query, str) or not query.strip():
        raise fail("Écrivez une requête.")
    if len(query) > MAX_LENGTH:
        raise fail("Requête trop longue.", 413)
    statements = split(query)
    if not statements:
        raise fail("Écrivez une requête.")
    if len(statements) > MAX_STATEMENTS:
        raise fail(f"Au plus {MAX_STATEMENTS} instructions à la fois.")

    # D'abord en lecture seule : une simple consultation ne peut alors rien abîmer.
    reader = _open(read_only=True)
    try:
        return {"wrote": False, "results": _execute(reader, statements, [])}
    except sqlite3.OperationalError as error:
        if "readonly database" not in str(error):
            raise fail(_explain(error)) from error
    except sqlite3.Error as error:
        raise fail(_explain(error)) from error
    finally:
        reader.close()

    writer = _open(read_only=False)
    try:
        writer.execute("BEGIN IMMEDIATE")
        seen: list = []
        results = _execute(writer, statements, seen)
        found = dangers(statements, seen)
        if found and not confirmed:
            writer.execute("ROLLBACK")
            return {"wrote": False, "confirm": found, "results": results}
        # La copie lit l'état d'avant : rien n'est encore enregistré.
        copy = backup.create(prefix="avant-sql", keep=30)
        writer.execute("COMMIT")
        return {"wrote": True, "backup": copy.name, "results": results}
    except sqlite3.Error as error:
        raise fail(_explain(error)) from error
    finally:
        if writer.in_transaction:
            writer.execute("ROLLBACK")
        writer.close()


def _explain(error: Exception) -> str:
    text = str(error)
    for found, said in (
        ("not authorized", "Instruction refusée ici (ATTACH, PRAGMA de réglage, BEGIN ou COMMIT)."),
        ("interrupted", f"Requête arrêtée : plus de {TIME_LIMIT} secondes."),
        ("FOREIGN KEY constraint failed", "Refusé : d'autres lignes dépendent de celles-ci (clé étrangère)."),
        ("database is locked", "La base est occupée, réessayez."),
    ):
        if found in text:
            return said
    return text


def schema() -> list:
    """Les tables, leurs colonnes et leur nombre de lignes."""
    connection = _open(read_only=True)
    try:
        names = [r[0] for r in connection.execute(
            "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite\\_%' ESCAPE '\\' "
            "AND name NOT LIKE 'django\\_%' ESCAPE '\\' ORDER BY name")]
        found = []
        for name in names:
            quoted = '"' + name.replace('"', '""') + '"'
            found.append({
                "name": name,
                "rows": connection.execute(f"SELECT COUNT(*) FROM {quoted}").fetchone()[0],
                "columns": [{"name": c[1], "type": c[2], "required": bool(c[3]), "default": c[4], "key": bool(c[5])}
                            for c in connection.execute(f"PRAGMA table_info({quoted})")],
            })
        return found
    finally:
        connection.close()
