from django.urls import path, re_path

from core import auth, console, functions, rest, rpc, server_info, storage
from core.web import reply

urlpatterns = [
    path("health", lambda request: reply({"ok": True})),
    path("eecc/serveur", server_info.public),
    re_path(r"^auth/v1/(?P<path>[a-z_/]+)$", auth.view),
    re_path(r"^rest/v1/rpc/(?P<name>[a-z_]+)$", rpc.view),
    re_path(r"^rest/v1/(?P<table_name>[A-Za-z_][A-Za-z0-9_]*)$", rest.view),
    re_path(r"^functions/v1/(?P<name>[a-z\-]+)$", functions.view),
    re_path(r"^storage/v1/object/public/(?P<bucket>[a-z\-]+)/(?P<path>.+)$", storage.public),
    re_path(r"^storage/v1/object/list/(?P<bucket>[a-z\-]+)$", storage.listing),
    re_path(r"^storage/v1/object/(?P<bucket>[a-z\-]+)/(?P<path>.+)$", storage.object_view),
    re_path(r"^storage/v1/object/(?P<bucket>[a-z\-]+)$", storage.object_view),
    re_path(r"^admin/v1/(?P<path>[A-Za-z0-9_\-/]+)$", console.view),
    path("internal/replay", console.register_replay),
]
