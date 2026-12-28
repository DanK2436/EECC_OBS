"""Le serveur, appelé comme le font les applications EECC."""
import base64
import copy
import hashlib
import hmac
import json
import tempfile
import time
from datetime import timedelta
from decimal import Decimal
from pathlib import Path

from django.conf import settings
from django.test import TestCase
from django.utils import timezone

from core import auth, backup, console, functions, rest, rpc
from core import models as m

STUDIO = "secret-de-regie-pour-les-essais"
PASSWORD = "Motdepasse-essai-1"


class Server(TestCase):
    def setUp(self):
        self.saved = copy.deepcopy(settings.CONF)
        self.temp = tempfile.TemporaryDirectory()
        root = Path(self.temp.name)
        settings.CONF.update(
            studio_secret_sha256=hashlib.sha256(STUDIO.encode()).hexdigest(),
            files_dir=str(root / "files"), archive_dir=str(root / "archive"),
            internal_port=1)  # aucune passerelle pendant les essais
        for throttle in (auth.by_account, auth.by_address, auth.signups, rest.comments, rest.views,
                         rpc.view_limit, rpc.join_limit, functions.otp_per_minute, functions.otp_per_hour,
                         functions.donations_per_hour):
            throttle.clear()

    def tearDown(self):
        settings.CONF.clear()
        settings.CONF.update(self.saved)
        self.temp.cleanup()

    def call(self, method, path, body=None, token=None, key=None, **headers):
        key = settings.CONF["anon_key"] if key is None else key
        extra = {f"HTTP_{k.upper().replace('-', '_')}": v for k, v in headers.items()}
        if key:
            extra["HTTP_APIKEY"] = key
        if token or key:
            extra["HTTP_AUTHORIZATION"] = f"Bearer {token or key}"
        return getattr(self.client, method)(
            path, data=json.dumps(body) if body is not None else "", content_type="application/json", **extra)

    def account(self, email="fidele@essai.org", *roles):
        response = self.call("post", "/auth/v1/signup", {"email": email, "password": PASSWORD,
                                                          "data": {"display_name": "Essai"}})
        self.assertEqual(response.status_code, 200, response.content)
        session = response.json()
        for role in roles:
            m.UserRole.objects.create(user_id=session["user"]["id"], role=role)
        return session


class Accounts(Server):
    def test_signup_login_refresh_logout(self):
        session = self.account()
        self.assertEqual(session["user"]["email"], "fidele@essai.org")
        login = self.call("post", "/auth/v1/token?grant_type=password",
                          {"email": "FIDELE@essai.org", "password": PASSWORD})
        self.assertEqual(login.status_code, 200)
        wrong = self.call("post", "/auth/v1/token?grant_type=password",
                          {"email": "fidele@essai.org", "password": "faux-mot-de-passe"})
        self.assertEqual(wrong.json()["error_code"], "invalid_credentials")
        renewed = self.call("post", "/auth/v1/token?grant_type=refresh_token",
                            {"refresh_token": login.json()["refresh_token"]})
        self.assertEqual(renewed.status_code, 200, renewed.content)
        token = renewed.json()["access_token"]
        self.assertEqual(self.call("get", "/auth/v1/user", token=token).status_code, 200)
        self.assertEqual(self.call("post", "/auth/v1/logout?scope=local", token=token).status_code, 204)
        self.assertNotEqual(self.call("get", "/auth/v1/user", token=token).status_code, 200)

    def test_no_key_no_access(self):
        self.assertEqual(self.call("get", "/rest/v1/sermons", key="").status_code, 401)
        self.assertEqual(self.call("get", "/rest/v1/sermons", key="eecc_public_faux").status_code, 401)

    def test_password_guessing_is_stopped(self):
        self.account()
        codes = [self.call("post", "/auth/v1/token?grant_type=password",
                           {"email": "fidele@essai.org", "password": "faux-mot-de-passe"}).status_code
                 for _ in range(10)]
        self.assertEqual(codes[-1], 429)


class Rows(Server):
    def test_visitors_only_read_what_is_published(self):
        m.Sermon.objects.create(title="Publié", speaker="P", is_published=True, date="2026-12-27")
        m.Sermon.objects.create(title="Brouillon", speaker="P", is_published=False, date="2026-12-27")
        rows = self.call("get", "/rest/v1/sermons?select=title,audio_url:podcast_url&order=date.desc").json()
        self.assertEqual(rows, [{"title": "Publié", "audio_url": None}])
        self.assertIn(self.call("post", "/rest/v1/sermons", {"title": "Pirate"}).status_code, (401, 403))
        # Comme Supabase : la demande passe, mais aucune ligne n'est touchée.
        self.call("delete", "/rest/v1/sermons?title=eq.Publié")
        self.call("patch", "/rest/v1/sermons?title=eq.Publié", {"title": "Pirate"})
        self.assertTrue(m.Sermon.objects.filter(title="Publié").exists())

    def test_each_person_keeps_their_own_bookmarks(self):
        first, second = self.account("a@essai.org"), self.account("b@essai.org")
        row = {"user_id": first["user"]["id"], "book": "Jean", "chapter": 3, "verse": 16}
        for _ in range(2):
            saved = self.call("post", "/rest/v1/user_bible_bookmarks?on_conflict=user_id,book,chapter,verse",
                              row, token=first["access_token"], prefer="resolution=merge-duplicates")
            self.assertLess(saved.status_code, 300, saved.content)
        mine = self.call("get", "/rest/v1/user_bible_bookmarks", token=first["access_token"]).json()
        self.assertEqual(len(mine), 1)
        self.assertEqual(self.call("get", "/rest/v1/user_bible_bookmarks", token=second["access_token"]).json(), [])
        forged = self.call("post", "/rest/v1/user_bible_bookmarks", row, token=second["access_token"])
        self.assertIn(forged.status_code, (401, 403))

    def test_single_object(self):
        session = self.account()
        found = self.client.get(
            f"/rest/v1/profiles?select=otp_verified&id=eq.{session['user']['id']}",
            HTTP_APIKEY=settings.CONF["anon_key"], HTTP_AUTHORIZATION=f"Bearer {session['access_token']}",
            HTTP_ACCEPT="application/vnd.pgrst.object+json")
        self.assertEqual(found.json(), {"otp_verified": False})

    def test_nobody_promotes_themselves(self):
        session = self.account()
        response = self.call("post", "/rest/v1/user_roles", {"user_id": session["user"]["id"], "role": "admin"},
                             token=session["access_token"])
        self.assertIn(response.status_code, (401, 403))


class Live(Server):
    def publish(self, live, **extra):
        return self.call("post", "/rest/v1/rpc/publish_studio_live", {
            "p_secret": STUDIO, "p_title": "Culte", "p_speaker": "Pasteur",
            "p_url": "http://127.0.0.1:8080/storage/v1/object/public/live/program/index.m3u8",
            "p_live": live, **extra})

    def test_live_is_announced_once(self):
        self.assertEqual(self.publish(True, p_secret="mauvais-secret-de-regie").status_code, 400)
        self.assertEqual(self.publish(True).status_code, 200)
        self.publish(True)
        live = self.call("post", "/rest/v1/rpc/get_studio_live", {}).json()[0]
        self.assertTrue(live["is_live"])
        self.publish(False)
        empty = self.client.post("/rest/v1/rpc/get_studio_live", data="null", content_type="application/json",
                                 HTTP_APIKEY=settings.CONF["anon_key"])
        self.assertEqual(empty.status_code, 200, empty.content)
        kinds = [r["kind"] for r in self.call("post", "/rest/v1/rpc/get_live_feed", {}).json()]
        self.assertEqual(kinds, ["live_started", "live_ended"])
        self.assertEqual(m.Event.objects.filter(status="live").count(), 0)

    def test_a_silent_studio_is_no_longer_live(self):
        self.publish(True)
        m.StudioLive.objects.filter(pk=1).update(updated_at=timezone.now() - timedelta(minutes=2))
        self.assertFalse(self.call("post", "/rest/v1/rpc/get_studio_live", {}).json()[0]["is_live"])

    def test_cameras_join_with_the_session_token(self):
        made = self.call("post", "/rest/v1/rpc/studio_upsert_router_session", {
            "p_secret": STUDIO, "p_session_code": "ABC123", "p_session_token": "jeton-camera",
            "p_studio_name": "Régie", "p_studio_host": "192.168.1.10", "p_router_gateway": "192.168.1.1"})
        self.assertEqual(made.status_code, 200, made.content)
        self.assertNotIn("session_token_hash", made.json())
        join = {"p_session_code": "ABC123", "p_session_token": "jeton-camera", "p_device_id": "tel-1",
                "p_device_name": "Téléphone"}
        self.assertTrue(self.call("post", "/rest/v1/rpc/camera_join_router_session", join).json()["connected"])
        bad = self.call("post", "/rest/v1/rpc/camera_join_router_session", {**join, "p_session_token": "faux"})
        self.assertEqual(bad.status_code, 400)


class Files(Server):
    def send(self, path, data=b"contenu", **headers):
        return self.client.post(path, data=data, content_type="application/octet-stream",
                                HTTP_APIKEY=settings.CONF["anon_key"], **headers)

    def test_only_the_studio_writes(self):
        url = "/storage/v1/object/podcasts/culte/a.mp3"
        self.assertEqual(self.send(url).status_code, 403)
        self.assertEqual(self.send(url, HTTP_X_STUDIO_SECRET=STUDIO).status_code, 200)
        self.assertEqual(self.send(url, HTTP_X_STUDIO_SECRET=STUDIO).status_code, 409)
        self.assertEqual(self.send(url, b"neuf", HTTP_X_STUDIO_SECRET=STUDIO, HTTP_X_UPSERT="true").status_code, 200)
        read = self.client.get("/storage/v1/object/public/podcasts/culte/a.mp3")
        self.assertEqual(b"".join(read.streaming_content), b"neuf")
        gone = self.client.delete("/storage/v1/object/podcasts", data=json.dumps({"prefixes": ["culte/a.mp3"]}),
                                  content_type="application/json", HTTP_APIKEY=settings.CONF["anon_key"],
                                  HTTP_X_STUDIO_SECRET=STUDIO)
        self.assertEqual(len(gone.json()), 1)

    def test_dangerous_names_are_refused(self):
        for name in ("../a.mp3", "a/../../a.mp3", "page.html", "con.mp3", ".cache.mp3", "a:b.mp3", "a\\..\\b.mp3"):
            response = self.send(f"/storage/v1/object/podcasts/{name}", HTTP_X_STUDIO_SECRET=STUDIO)
            self.assertGreaterEqual(response.status_code, 400, name)
        self.assertFalse(list(Path(settings.CONF["files_dir"]).rglob("*.mp3")))


class Money(Server):
    def setUp(self):
        super().setUp()
        self.partners = config_partners = {}
        self.real_partners, functions.config.partners = functions.config.partners, lambda: config_partners

    def tearDown(self):
        functions.config.partners = self.real_partners
        super().tearDown()

    def test_donation_without_keys_is_recorded_as_pending(self):
        response = self.call("post", "/functions/v1/create-donation-intent",
                             {"amount": 10, "currency": "usd", "donor_phone": "+243000000000"})
        self.assertEqual(response.status_code, 200, response.content)
        self.assertEqual(response.json()["ussd_status"], "secrets_not_configured")
        self.assertEqual(m.Donation.objects.get().status, "pending")

    def test_only_a_signed_webhook_confirms_a_donation(self):
        row = m.Donation.objects.create(reference="DON-1", amount=Decimal("10"), currency="USD",
                                        method="mobile_money")
        self.partners["MAISHAPAY_WEBHOOK_SECRET"] = "cle-webhook"
        raw = json.dumps({"reference": "DON-1", "status": "SUCCESS", "fee": 0.5})

        def notify(signature):
            return self.client.post("/functions/v1/maishapay-webhook", data=raw, content_type="application/json",
                                    HTTP_X_MAISHAPAY_SIGNATURE=signature)

        self.assertEqual(notify("sha256=" + base64.b64encode(b"faux").decode()).status_code, 401)
        good = base64.b64encode(hmac.new(b"cle-webhook", raw.encode(), hashlib.sha256).digest()).decode()
        self.assertEqual(notify("sha256=" + good).json()["status"], "confirmed")
        row.refresh_from_db()
        self.assertEqual((row.status, row.provider_fee), ("confirmed", Decimal("0.50")))
        self.assertTrue(notify("sha256=" + good).json()["idempotent"])

    def test_withdrawal_needs_role_balance_and_code(self):
        m.Donation.objects.create(reference="DON-2", amount=Decimal("100"), currency="USD",
                                  method="card", status="confirmed")
        order = {"amount_gross": 60, "fee": 1, "currency": "USD", "destination_account": "+243000000000",
                 "destination_provider": "M-Pesa"}
        plain = self.account()
        self.assertEqual(self.call("post", "/functions/v1/create-withdrawal-request", order,
                                   token=plain["access_token"]).status_code, 403)
        treasurer = self.account("t@essai.org", "treasurer")
        token = treasurer["access_token"]
        first = self.call("post", "/functions/v1/create-withdrawal-request", order, token=token)
        self.assertEqual(first.status_code, 200, first.content)
        # La demande en brouillon ne réserve rien ; une fois le code demandé, la somme est retenue.
        row = m.WithdrawalRequest.objects.get()
        salt = "sel"
        row.status, row.otp_hash, row.otp_salt = "pending_otp", functions.otp_hash("ABCDE", salt), salt
        row.otp_expires_at = timezone.now() + timedelta(minutes=5)
        row.save()
        self.assertEqual(self.call("post", "/functions/v1/create-withdrawal-request", order,
                                   token=token).status_code, 400)
        attempt = {"withdrawal_id": str(row.pk), "otp_code": "ZZZZZ"}
        self.assertEqual(self.call("post", "/functions/v1/withdrawal-verify-otp", attempt, token=token)
                         .status_code, 503)
        self.partners["MAISHAPAY_SECRET_KEY"] = "essai"
        sent = []
        real, functions.http_post = functions.http_post, lambda *a, **k: (
            sent.append(json.loads(a[1])) or (200, {}, '{"transaction_id":"TX1"}'))
        try:
            for left in (4, 3):
                wrong = self.call("post", "/functions/v1/withdrawal-verify-otp", attempt, token=token)
                self.assertEqual(wrong.json()["remaining_attempts"], left, wrong.content)
            self.assertEqual(sent, [])
            done = self.call("post", "/functions/v1/withdrawal-verify-otp",
                             {**attempt, "otp_code": "abcde"}, token=token)
            self.assertEqual(done.json()["status"], "completed", done.content)
            again = self.call("post", "/functions/v1/withdrawal-verify-otp",
                              {**attempt, "otp_code": "abcde"}, token=token)
            self.assertEqual(again.status_code, 400)
        finally:
            functions.http_post = real
        self.assertEqual([s["amount"] for s in sent], [59.0])


class Console(Server):
    def test_admin_needs_password_authenticator_and_the_server_itself(self):
        self.account("chef@essai.org", "admin")
        credentials = {"email": "chef@essai.org", "password": PASSWORD}
        remote = self.client.post("/admin/v1/session", data=json.dumps(credentials), content_type="application/json",
                                  HTTP_APIKEY=settings.CONF["anon_key"], HTTP_X_FORWARDED_FOR="8.8.8.8")
        self.assertEqual(remote.json()["error_code"], "totp_setup_local_only", remote.content)
        setup = self.call("post", "/admin/v1/session", credentials)
        self.assertEqual(setup.json()["error_code"], "totp_setup", setup.content)
        secret = setup.json()["secret"]
        code = console.totp_code(secret, int(time.time()) // 30)
        opened = self.call("post", "/admin/v1/session", {**credentials, "code": code})
        self.assertEqual(opened.status_code, 200, opened.content)
        token = opened.json()["access_token"]
        self.assertEqual(self.call("get", "/admin/v1/overview", token=token).status_code, 200)
        replay = self.call("post", "/admin/v1/session", {**credentials, "code": code})
        self.assertEqual(replay.status_code, 401)
        # Un jeton obtenu sans Authenticator n'ouvre rien.
        plain = self.call("post", "/auth/v1/token?grant_type=password", credentials).json()["access_token"]
        self.assertEqual(self.call("get", "/admin/v1/overview", token=plain).status_code, 403)
        for page in ("users", "tables", "tables/profiles", "audit", "settings", "lives", "backups"):
            self.assertEqual(self.call("get", f"/admin/v1/{page}", token=token).status_code, 200, page)
        # La console n'envoie pas la clé des applications : son jeton suffit.
        refreshed = self.call("post", "/admin/v1/refresh", {"refresh_token": opened.json()["refresh_token"]}, key="")
        self.assertEqual(refreshed.status_code, 200, refreshed.content)
        token = refreshed.json()["access_token"]
        self.assertEqual(self.call("get", "/admin/v1/overview", token=token, key="").status_code, 200)
        profiles = self.call("get", "/admin/v1/tables/profiles", token=token).json()
        self.assertNotIn("registration_otp_hash", profiles["columns"])


class Backups(Server):
    def test_backup_contains_a_sound_database(self):
        real = backup.config.data_dir
        backup.config.data_dir = lambda: Path(self.temp.name)
        try:
            name = settings.DATABASES["default"]["NAME"]
            if "memory" in str(name):
                self.skipTest("base en mémoire pendant les essais")
            self.assertTrue(backup.create().is_file())
        finally:
            backup.config.data_dir = real


class Import(Server):
    def test_data_comes_over_and_old_passwords_are_confirmed_once(self):
        from core import importer

        old = "https://ancien.supabase.co"
        user = "7b9b4a2e-3f5a-4f7e-9a51-0b0d2d1f4c11"
        sermon = "1c0a3f7a-8a1e-4a41-9d55-3b7f3a1d9e22"
        tables = {
            "profiles": [{"id": user, "email": "ancien@essai.org", "display_name": "Ancien", "otp_verified": True,
                          "created_at": "2026-01-02T03:04:05.123456+00:00"}],
            "user_roles": [{"id": "0d4f1c5e-0000-4000-8000-000000000001", "user_id": user, "role": "treasurer"}],
            "sermons": [{"id": sermon, "title": "Ancienne prédication", "speaker": "P", "date": "2026-02-01",
                         "is_published": True, "scripture_refs": "Jean 3:16", "colonne_inconnue": 1,
                         "podcast_url": old + "/storage/v1/object/public/podcasts/a.mp3"},
                        {"id": "pas-un-identifiant", "title": "Ligne abîmée", "speaker": "P", "date": "2026-02-01"}],
        }

        class Fake:
            def __init__(self, url, service_key):
                self.url = url

            def json(self, path, body=None):
                if path.startswith("/auth/v1/admin/users"):
                    return {"users": [{"id": user, "email": "Ancien@essai.org", "user_metadata": {"display_name": "Ancien"}}]}
                if path.startswith("/rest/v1/"):
                    return tables.get(path.split("/")[3].split("?")[0], [])
                return []

        real = importer.Source, importer.config.load, importer.config.data_dir, auth._legacy_password
        conf = {**settings.CONF, "public_url": "https://neuf.eglise.org"}
        importer.Source = Fake
        importer.config.load = lambda create=False: conf
        importer.config.data_dir = lambda: Path(self.temp.name)
        try:
            importer.run(old, "cle-de-service", "", lambda line: None)
            importer.run(old, "cle-de-service", "", lambda line: None)  # relancée, rien ne double
            self.assertEqual(m.AuthUser.objects.count(), 1)
            self.assertEqual(m.UserRole.objects.filter(role="treasurer").count(), 1)
            self.assertEqual(m.Profile.objects.get().created_at.year, 2026)
            self.assertEqual(m.Sermon.objects.get().podcast_url,
                             "https://neuf.eglise.org/storage/v1/object/public/podcasts/a.mp3")
            auth._legacy_password = lambda email, password: password == PASSWORD
            credentials = {"email": "ancien@essai.org", "password": PASSWORD}
            first = self.call("post", "/auth/v1/token?grant_type=password", credentials)
            self.assertEqual(first.status_code, 200, first.content)
            auth._legacy_password = lambda email, password: self.fail("Supabase ne doit plus être interrogé")
            self.assertEqual(self.call("post", "/auth/v1/token?grant_type=password", credentials).status_code, 200)
        finally:
            importer.Source, importer.config.load, importer.config.data_dir, auth._legacy_password = real
