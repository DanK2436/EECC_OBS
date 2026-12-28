"""Les commandes du serveur : « manage.py eecc <action> »."""
import getpass
import hashlib
import os
import secrets
from pathlib import Path

from django.conf import settings
from django.core.management import BaseCommand, CommandError, call_command

from core import backup, config
from core import models as m

ACTIONS = ("setup", "configure", "admin", "studio-secret", "key", "url", "backup", "restore", "import-supabase", "info", "serve")


# Ce que « configure » a le droit de changer : jamais les clés.
SETTABLE = {"bind": str, "http_port": int, "https_port": int, "tls_cert": str, "tls_key": str, "ffmpeg": str,
            "public_url": str, "files_dir": str, "archive_dir": str, "live_dir": str, "console_dir": str,
            "backup_dir": str,
            "live_idle_seconds": int, "segment_seconds": int}


def ask_password(label: str, minimum: int) -> str:
    first = getpass.getpass(f"{label} : ")
    if len(first) < minimum:
        raise CommandError(f"Au moins {minimum} caractères.")
    if first != getpass.getpass("Encore une fois : "):
        raise CommandError("Les deux saisies diffèrent.")
    return first


def save_setting(**changes) -> None:
    conf = config.load()
    conf.update(changes)
    config.write_json(config.data_dir() / "config.json", conf)
    settings.CONF.update(changes)


class Command(BaseCommand):
    help = "Installe et administre le serveur EECC."
    requires_system_checks = []

    def add_arguments(self, parser):
        parser.add_argument("action", choices=ACTIONS)
        parser.add_argument("value", nargs="?", help="adresse, nom de clé ou fichier selon l'action")
        parser.add_argument("more", nargs="*", help="configure : autres réglages nom=valeur")
        parser.add_argument("--file", help="studio-secret : fichier studio.secret de la régie")
        parser.add_argument("--generate", help="studio-secret : en créer un nouveau dans ce fichier")
        parser.add_argument("--reset-totp", action="store_true", help="admin : réinitialiser Authenticator")
        parser.add_argument("--anon-key", default="", help="import-supabase : clé publique du projet")
        parser.add_argument("--without-files", action="store_true")

    def handle(self, *args, action, value, **options):
        getattr(self, "do_" + action.replace("-", "_"))(value, options)

    def do_setup(self, value, options):
        call_command("migrate", verbosity=0, interactive=False)
        m.StudioLive.objects.get_or_create(pk=1)
        m.TreasurySettings.objects.get_or_create(pk=1)
        m.AppEcosystemConfig.objects.get_or_create(pk=1)
        for name in ("files_dir", "live_dir", "archive_dir", "backup_dir"):
            Path(settings.CONF[name]).mkdir(parents=True, exist_ok=True)
        self.stdout.write("Base prête.")
        self.do_info(value, options)

    def do_configure(self, value, options):
        changes = {}
        for item in [value, *options["more"]]:
            name, separator, text = (item or "").partition("=")
            if not separator or name not in SETTABLE:
                raise CommandError("Réglages possibles (nom=valeur) : " + ", ".join(SETTABLE))
            try:
                changes[name] = SETTABLE[name](text)
            except ValueError as error:
                raise CommandError(f"{name} : un nombre est attendu") from error
        # Le mot de passe du certificat ne passe jamais par la ligne de commande.
        if str(changes.get("tls_cert", "")).lower().endswith((".pfx", ".p12")):
            changes["tls_password"] = os.environ.get("EECC_TLS_PASSWORD") or getpass.getpass(
                "Mot de passe du certificat : ")
        save_setting(**changes)
        self.stdout.write("Réglages enregistrés. Redémarrez le serveur.")

    def do_info(self, value, options):
        conf = settings.CONF
        self.stdout.write(f"Adresse du serveur : {conf['public_url']}")
        self.stdout.write(f"Clé publique des applications : {conf['anon_key']}")
        self.stdout.write("Secret de régie : " + ("enregistré" if conf["studio_secret_sha256"] else "à enregistrer"))
        self.stdout.write(f"Données : {config.data_dir()}")

    def do_admin(self, value, options):
        if not value or "@" not in value:
            raise CommandError("Donnez l'adresse e-mail : manage.py eecc admin vous@exemple.org")
        from django.contrib.auth.hashers import make_password

        from core.auth import create_user
        email = value.strip().lower()
        password = ask_password("Mot de passe de l'administrateur (10 caractères au moins)", 10)
        user = m.AuthUser.objects.filter(email=email).first()
        if user is None:
            user = create_user(email, password, {}, role="admin")
        else:
            user.password, user.banned, user.legacy = make_password(password), False, False
        if options["reset_totp"]:
            user.totp_secret, user.totp_enabled, user.totp_last_step = "", False, 0
        user.save()
        m.UserRole.objects.get_or_create(user_id=user.id, role="admin")
        m.Profile.objects.filter(id=user.id).update(otp_verified=True)
        self.stdout.write("Administrateur prêt. Ouvrez la console sur ce serveur pour activer Authenticator.")

    def do_studio_secret(self, value, options):
        if options["generate"]:
            target = Path(options["generate"])
            if target.exists():
                raise CommandError(f"{target} existe déjà : choisissez un autre nom.")
            secret = secrets.token_hex(24)
            target.write_text(secret, encoding="utf-8")
            self.stdout.write(f"Nouveau secret écrit dans {target}. Copiez-le sur le PC de la régie, "
                              "dans %APPDATA%\\EECC_Studio\\studio.secret, puis effacez cette copie.")
        elif options["file"]:
            secret = Path(options["file"]).read_text(encoding="utf-8-sig").strip()
        else:
            secret = getpass.getpass("Secret de la régie (contenu de studio.secret) : ").strip()
        if len(secret) < 16:
            raise CommandError("Ce secret est trop court (16 caractères au moins).")
        save_setting(studio_secret_sha256=hashlib.sha256(secret.encode()).hexdigest())
        self.stdout.write("Secret de régie enregistré (seule son empreinte est gardée).")

    def do_key(self, value, options):
        from core.console import PARTNER_KEYS
        if value not in PARTNER_KEYS:
            raise CommandError("Noms possibles : " + ", ".join(PARTNER_KEYS))
        entered = getpass.getpass(f"{value} (vide pour effacer) : ").strip()
        partners = config.partners()
        if entered:
            partners[value] = entered
        else:
            partners.pop(value, None)
        config.save_partners(partners)
        self.stdout.write("Enregistré." if entered else "Effacé.")

    def do_url(self, value, options):
        if not value or not value.startswith(("http://", "https://")):
            raise CommandError("Exemple : manage.py eecc url https://api.mon-eglise.org")
        save_setting(public_url=value.rstrip("/"))
        self.stdout.write(f"Adresse publique : {value.rstrip('/')}. Redémarrez le serveur.")

    def do_backup(self, value, options):
        made = backup.create()
        self.stdout.write(f"Copie : {made}" + ("" if made.suffix == ".eecc" else " (non chiffrée)"))

    def do_restore(self, value, options):
        if not value or not Path(value).is_file():
            raise CommandError("Donnez le fichier de la copie. Arrêtez d'abord le serveur.")
        phrase = getpass.getpass("Phrase des copies : ") if value.endswith(".eecc") else ""
        backup.restore(Path(value), phrase)
        self.stdout.write("Base et réglages remis. Redémarrez le serveur.")

    def do_import_supabase(self, value, options):
        from core import importer
        if not value:
            raise CommandError("Donnez l'adresse : manage.py eecc import-supabase https://xxxx.supabase.co")
        call_command("migrate", verbosity=0, interactive=False)
        # Saisie masquée, jamais enregistrée.
        service_key = getpass.getpass("Clé secrète (service_role) du projet Supabase : ").strip()
        importer.run(value, service_key, options["anon_key"], self.stdout.write, not options["without_files"])

    def do_serve(self, value, options):
        from waitress import serve

        from eecc.wsgi import application
        call_command("migrate", verbosity=0, interactive=False)
        self.stdout.write(f"API sur 127.0.0.1:{settings.CONF['django_port']}")
        serve(application, host="127.0.0.1", port=settings.CONF["django_port"], threads=16,
              max_request_body_size=5 * 1024**3, channel_timeout=300, ident=None,
              clear_untrusted_proxy_headers=False)
