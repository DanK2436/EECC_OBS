from django.apps import AppConfig


class CoreConfig(AppConfig):
    name = "core"
    default_auto_field = "django.db.models.BigAutoField"

    def ready(self):
        from django.db.backends.signals import connection_created

        from core import triggers  # noqa: F401  (branche les déclencheurs)
        from core.sqlconsole import add_functions

        def prepare(sender, connection, **_):
            if connection.vendor == "sqlite":
                add_functions(connection.connection)

        connection_created.connect(prepare, weak=False)
