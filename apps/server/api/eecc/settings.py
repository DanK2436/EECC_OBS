from core import config

CONF = config.load(create=True)

SECRET_KEY = CONF["secret_key"]
DEBUG = False
# Django n'écoute que sur ce PC : seule la passerelle Rust est ouverte au réseau.
ALLOWED_HOSTS = ["127.0.0.1", "localhost", "testserver"]
INSTALLED_APPS = ["core"]
MIDDLEWARE = ["core.web.ApiMiddleware"]
ROOT_URLCONF = "eecc.urls"
WSGI_APPLICATION = "eecc.wsgi.application"
DATABASES = {
    "default": {
        "ENGINE": "django.db.backends.sqlite3",
        "NAME": config.data_dir() / "eecc.sqlite3",
        "TEST": {"NAME": config.data_dir() / "essais.sqlite3"},
        "OPTIONS": {
            "timeout": 20,
            "transaction_mode": "IMMEDIATE",
            "init_command": "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;",
        },
    }
}
PASSWORD_HASHERS = ["django.contrib.auth.hashers.ScryptPasswordHasher"]
USE_TZ = True
TIME_ZONE = "UTC"
APPEND_SLASH = False
# Les envois de fichiers sont lus au fil de l'eau, avec leurs propres limites par bac.
DATA_UPLOAD_MAX_MEMORY_SIZE = 2 * 1024 * 1024
LOGGING = {
    "version": 1,
    "disable_existing_loggers": False,
    "handlers": {"console": {"class": "logging.StreamHandler"}},
    "root": {"handlers": ["console"], "level": "WARNING"},
}
