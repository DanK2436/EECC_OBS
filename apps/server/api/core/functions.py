"""/functions/v1/<nom> : les six fonctions que Supabase exécutait (codes par e-mail, dons, retraits).

Les clés de Brevo et MaishaPay sont dans data/partners.json, sur ce serveur seulement.
"""
import base64
import hashlib
import hmac
import html
import json
import logging
import secrets
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from datetime import timedelta
from decimal import Decimal, InvalidOperation

from django.conf import settings
from django.db import transaction
from django.utils import timezone

from core import config
from core import models as m
from core.rpc import mask_email, treasury_available_balance
from core.web import ApiError, Throttle, audit, identify, reply

log = logging.getLogger("eecc")

OTP_CHARS = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ"
MAX_ATTEMPTS = 5
# Personne ne doit pouvoir inonder une boîte d'e-mails en boucle.
otp_per_minute = Throttle(1, 30)
otp_per_hour = Throttle(8, 3600)
donations_per_hour = Throttle(30, 3600)

MAISHAPAY_REST = "https://marchand.maishapay.online/api/payment/rest/vers1.0/merchant"
MAISHAPAY_CHECKOUT = "https://marchand.maishapay.online/payment/vers1.0/merchant/checkout"
MAISHAPAY_API = "https://api.maishapay.net/v1"


def fail(status: int, message: str, **extra) -> ApiError:
    return ApiError(status, {"error": message, **extra})


def key(name: str, default: str = "") -> str:
    return str(config.partners().get(name) or default)


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def http_post(url: str, data: bytes, headers: dict, redirect: bool = True):
    """(statut, en-têtes, corps). Jamais d'exception pour un refus du prestataire."""
    request = urllib.request.Request(url, data=data, headers={"User-Agent": "eecc-server", **headers})
    opener = urllib.request.build_opener() if redirect else urllib.request.build_opener(_NoRedirect)
    try:
        with opener.open(request, timeout=25) as response:
            return response.status, response.headers, response.read(200_000).decode("utf-8", "replace")
    except urllib.error.HTTPError as error:
        return error.code, error.headers, error.read(200_000).decode("utf-8", "replace")


def json_or_empty(text: str) -> dict:
    try:
        value = json.loads(text)
    except ValueError:
        return {}
    return value if isinstance(value, dict) else {}


# --- Codes à 5 caractères ----------------------------------------------------------------
def new_otp() -> str:
    return "".join(secrets.choice(OTP_CHARS) for _ in range(5))


def otp_hash(code: str, salt: str) -> str:
    return hashlib.sha256((code.strip().upper() + salt).encode()).hexdigest()


def otp_matches(code: str, salt: str, expected: str) -> bool:
    return hmac.compare_digest(otp_hash(code, salt or ""), expected or "")


def send_email(sender: str, sender_name: str, target: str, subject: str, code: str, note: str) -> None:
    api_key = key("BREVO_API_KEY")
    if not api_key:
        raise fail(500, "BREVO_API_KEY non configurée sur le serveur.")
    content = (
        '<div style="font-family:Segoe UI,Arial,sans-serif;max-width:460px;margin:auto;padding:24px;'
        'background:#0e1424;color:#f4f6fb;border-radius:14px">'
        f'<h2 style="margin:0 0 12px;color:#e6b84c">EECC</h2><p>{html.escape(note)}</p>'
        f'<p style="font-size:34px;letter-spacing:10px;font-weight:700;text-align:center">{code}</p>'
        "<p style=\"font-size:12px;color:#9aa4bd\">Ne communiquez ce code à personne.</p></div>")
    body = json.dumps({"sender": {"name": sender_name, "email": sender}, "to": [{"email": target}],
                       "subject": subject, "htmlContent": content}).encode()
    try:
        status, _, answer = http_post("https://api.brevo.com/v3/smtp/email", body,
                                      {"api-key": api_key, "Content-Type": "application/json"})
    except OSError as error:
        raise fail(502, "Brevo est injoignable. Réessayez.") from error
    if status >= 300:
        detail = json_or_empty(answer)
        raise fail(502, f"Échec d'envoi de l'e-mail (Brevo : {detail.get('message') or detail.get('code') or status}). "
                        f"Vérifiez la clé BREVO_API_KEY et que l'expéditeur {mask_email(sender)} est validé dans Brevo.")


def signed_in(ctx) -> m.AuthUser:
    user = m.AuthUser.objects.filter(id=ctx.user_id).first() if ctx.user_id else None
    if not user or user.banned:
        raise fail(401, "Session invalide")
    return user


def treasury_user(ctx) -> m.AuthUser:
    user = signed_in(ctx)
    if not ({"treasurer", "admin"} & ctx.roles):
        raise fail(403, "Permissions insuffisantes (Rôle Admin ou Trésorier requis)")
    return user


def treasury_settings() -> m.TreasurySettings:
    return m.TreasurySettings.objects.get_or_create(pk=1)[0]


def _sender() -> tuple:
    conf = treasury_settings()
    sender = (key("BREVO_SENDER_EMAIL") or conf.sender_email or "").strip()
    if not sender:
        raise fail(500, "Expéditeur Brevo non configuré : renseignez BREVO_SENDER_EMAIL "
                        "ou l'expéditeur de la trésorerie (adresse validée dans Brevo).")
    return sender, key("BREVO_SENDER_NAME", "Sécurité EECC")


def _withdrawal(value) -> m.WithdrawalRequest:
    try:
        key_ = uuid.UUID(str(value))
    except ValueError as error:
        raise fail(404, "Demande de retrait introuvable") from error
    found = m.WithdrawalRequest.objects.filter(pk=key_).first()
    if not found:
        raise fail(404, "Demande de retrait introuvable")
    return found


def brevo_send_otp(ctx, body: dict):
    user = signed_in(ctx)
    purpose = str(body.get("purpose") or ("withdrawal" if body.get("withdrawal_id") else "registration"))
    if purpose != "registration":
        treasury_user(ctx)
    sender, sender_name = _sender()
    who = (user.id, purpose)
    if otp_per_minute.blocked(who) or otp_per_hour.blocked(who):
        raise fail(429, "Un code vient d'être envoyé. Patientez avant d'en demander un autre.")
    conf = treasury_settings()
    minutes = conf.otp_validity_minutes or 5
    code, salt = new_otp(), str(uuid.uuid4())
    now = timezone.now()
    expires = now + timedelta(minutes=minutes)

    if purpose == "registration":
        profile = m.Profile.objects.get(id=user.id)
        # Le code ne part qu'à l'adresse du compte : c'est elle qu'il prouve.
        profile.registration_otp_hash, profile.registration_otp_salt = otp_hash(code, salt), salt
        profile.registration_otp_expires_at, profile.registration_otp_attempts = expires, 0
        profile.save()
        send_email(sender, "EECC TV — Compte Fidèle", user.email, f"[EECC TV] Votre code de validation : {code}",
                   code, f"Voici le code qui valide votre compte. Il expire dans {minutes} minutes.")
        target = user.email
    else:
        target = (conf.verified_security_email or "").strip()
        if not target:
            raise fail(400, "Aucune adresse e-mail de sécurité configurée")
        if purpose == "admin_login":
            conf.admin_otp_hash, conf.admin_otp_salt = otp_hash(code, salt), salt
            conf.admin_otp_expires_at, conf.admin_otp_attempts = expires, 0
            conf.save()
            send_email(sender, sender_name, target, f"[EECC Studio] Code de connexion Trésorerie : {code}", code,
                       f"Code de connexion à la trésorerie. Il expire dans {minutes} minutes.")
            audit(user.id, "ADMIN_LOGIN_OTP_SENT", "treasury_settings", 1,
                  {"masked_email": mask_email(target), "expires_at": expires}, ctx)
        else:
            withdrawal = _withdrawal(body.get("withdrawal_id"))
            # Une demande déjà validée ne repasse jamais « en attente de code » (double paiement).
            armed = m.WithdrawalRequest.objects.filter(
                pk=withdrawal.pk, status__in=("draft", "pending_otp", "otp_expired")).update(
                status="pending_otp", otp_hash=otp_hash(code, salt), otp_salt=salt, otp_attempts=0,
                otp_expires_at=expires, updated_at=now)
            if not armed:
                raise fail(409, f"Impossible d'envoyer un code : cette demande est au statut « {withdrawal.status} ».")
            send_email(sender, sender_name, target, f"[EECC Trésorerie] Code de confirmation de retrait : {code}",
                       code, f"Retrait {withdrawal.reference} : {withdrawal.amount_gross} {withdrawal.currency} vers "
                             f"{withdrawal.destination_provider}. Si vous n'êtes pas à l'origine de cette demande, "
                             "contactez immédiatement l'administrateur de l'église.")
            audit(user.id, "OTP_SENT", "withdrawal_requests", withdrawal.pk,
                  {"reference": withdrawal.reference, "masked_email": mask_email(target), "expires_at": expires}, ctx)
            purpose = "withdrawal"
    otp_per_minute.hit(who)
    otp_per_hour.hit(who)
    return {"success": True, "purpose": purpose, "masked_email": mask_email(target), "expires_in_minutes": minutes}


def verify_account_otp(ctx, body: dict):
    user = signed_in(ctx)
    code = body.get("otp_code")
    if not isinstance(code, str) or len(code.strip()) != 5:
        raise fail(400, "Le code OTP doit contenir exactement 5 caractères.")
    now = timezone.now()

    if body.get("purpose") == "admin_login":
        treasury_user(ctx)
        with transaction.atomic():
            conf = treasury_settings()
            if not conf.admin_otp_hash:
                raise fail(400, "Aucun OTP administrateur actif.")
            if conf.admin_otp_expires_at and conf.admin_otp_expires_at < now:
                raise fail(400, "Code OTP expiré.")
            if conf.admin_otp_attempts >= MAX_ATTEMPTS:
                raise fail(403, "Trop de tentatives. Demandez un nouveau code.")
            good = otp_matches(code, conf.admin_otp_salt, conf.admin_otp_hash)
            if good:
                conf.admin_otp_hash = conf.admin_otp_salt = None
                conf.admin_otp_attempts = 0
            else:
                conf.admin_otp_attempts += 1
            conf.save()
        if not good:
            raise fail(400, "Code OTP administrateur incorrect.")
        audit(user.id, "ADMIN_LOGIN_OTP_VERIFIED", "treasury_settings", 1, {}, ctx)
        return {"success": True, "verified": True, "purpose": "admin_login"}

    with transaction.atomic():
        profile = m.Profile.objects.get(id=user.id)
        if not profile.registration_otp_hash:
            raise fail(400, "Aucun code OTP actif pour ce compte.")
        if profile.registration_otp_expires_at and profile.registration_otp_expires_at < now:
            raise fail(400, "Ce code a expiré. Demandez un renvoi.")
        if profile.registration_otp_attempts >= MAX_ATTEMPTS:
            raise fail(403, "Nombre maximal d'essais atteint. Renvoyez un nouveau code.")
        good = otp_matches(code, profile.registration_otp_salt, profile.registration_otp_hash)
        if good:
            profile.otp_verified, profile.otp_verified_at = True, now
            profile.registration_otp_hash = profile.registration_otp_salt = None
            profile.registration_otp_attempts = 0
        else:
            profile.registration_otp_attempts += 1
        profile.save()
    if not good:
        raise fail(400, "Code de validation incorrect.")
    return {"success": True, "verified": True, "purpose": "registration"}


# --- Retraits ------------------------------------------------------------------------------
def cents(value, label: str) -> int:
    try:
        number = Decimal(str(value))
        if not number.is_finite() or abs(number) > Decimal("999999999"):
            raise InvalidOperation
        return int((number * 100).quantize(Decimal(1)))
    except (InvalidOperation, ValueError, TypeError) as error:
        raise fail(400, label) from error


def create_withdrawal_request(ctx, body: dict):
    user = treasury_user(ctx)
    gross = cents(body.get("amount_gross"), "Montant brut invalide")
    fee = cents(body.get("fee") or 0, "Frais invalides")
    if gross <= 0:
        raise fail(400, "Montant brut invalide")
    if fee < 0 or fee >= gross:
        raise fail(400, "Frais invalides (ils doivent être positifs et inférieurs au montant brut)")
    net = gross - fee
    if body.get("amount_net") is not None and cents(body["amount_net"], "Montant net invalide") != net:
        raise fail(400, "Montant net incohérent : il doit être égal au brut moins les frais")
    currency = str(body.get("currency") or "USD").strip().upper()
    if currency not in ("USD", "GBP", "FCFA", "FC"):
        raise fail(400, "Devise non prise en charge (USD, GBP, FCFA, FC)")
    account, provider = body.get("destination_account"), body.get("destination_provider")
    if not account or not provider:
        raise fail(400, "Destination et fournisseur requis")
    available = treasury_available_balance(currency)
    if gross > int(available * 100):
        raise fail(400, "Solde insuffisant pour ce retrait", available=float(available), currency=currency)
    reference = f"WDR-{timezone.now():%Y%m%d}-{secrets.token_hex(3).upper()}"
    row = m.WithdrawalRequest.objects.create(
        reference=reference, requested_by=user.id, amount_gross=Decimal(gross) / 100, fee=Decimal(fee) / 100,
        amount_net=Decimal(net) / 100, currency=currency, destination_account=str(account)[:80],
        destination_provider=str(provider)[:60], status="draft")
    summary = {"reference": reference, "amount_gross": row.amount_gross, "fee": row.fee,
               "amount_net": row.amount_net, "currency": currency}
    audit(user.id, "WITHDRAWAL_INITIATED", "withdrawal_requests", row.pk,
          {**summary, "destination_provider": row.destination_provider}, ctx)
    return {"success": True, "withdrawal": {"id": str(row.pk), "status": "draft", **summary}}


def withdrawal_verify_otp(ctx, body: dict):
    secret = key("MAISHAPAY_SECRET_KEY")
    # Sans clé, aucun argent ne peut partir : refus avant de consommer le code.
    if not secret:
        raise fail(503, "Décaissement non configuré : MAISHAPAY_SECRET_KEY manque côté serveur. "
                        "Aucun retrait n'a été effectué.")
    user = treasury_user(ctx)
    code = body.get("otp_code")
    if not body.get("withdrawal_id") or not isinstance(code, str) or len(code.strip()) != 5:
        raise fail(400, "Le code de vérification doit comporter exactement 5 caractères.")
    now = timezone.now()
    refusal = None
    with transaction.atomic():
        row = _withdrawal(body["withdrawal_id"])
        if row.status != "pending_otp":
            raise fail(400, f"La demande n'est pas en attente de code (statut actuel: {row.status})")
        if not row.otp_expires_at or row.otp_expires_at < now:
            row.status = "otp_expired"
            refusal = fail(400, "Le code de vérification a expiré. Veuillez demander un nouveau code.")
        elif row.otp_attempts >= MAX_ATTEMPTS:
            row.status = "locked"
            refusal = fail(403, "Nombre maximal d'essais atteint. Cette demande a été verrouillée.")
        else:
            row.otp_attempts += 1
            if otp_matches(code, row.otp_salt, row.otp_hash):
                row.status, row.otp_verified_at = "otp_verified", now
            else:
                if row.otp_attempts >= MAX_ATTEMPTS:
                    row.status = "locked"
                refusal = fail(400, "Code de vérification incorrect.",
                               remaining_attempts=max(0, MAX_ATTEMPTS - row.otp_attempts))
        row.updated_at = now
        row.save()
    if refusal:
        audit(user.id, "OTP_FAILED_ATTEMPT", "withdrawal_requests", row.pk,
              {"attempts": row.otp_attempts, "status": row.status}, ctx)
        raise refusal
    audit(user.id, "OTP_VERIFIED_SUCCESS", "withdrawal_requests", row.pk, {"reference": row.reference}, ctx)

    # La demande est « otp_verified » : une seule validation arrive jusqu'ici.
    with transaction.atomic():
        available = treasury_available_balance(row.currency, exclude=row.pk)
        enough = row.amount_gross <= available
        row.status = "processing" if enough else "failed"
        if not enough:
            row.failure_reason, row.processed_at = "Solde insuffisant au moment du décaissement", now
        row.save()
    if not enough:
        audit(user.id, "WITHDRAWAL_FAILED", "withdrawal_requests", row.pk,
              {"reference": row.reference, "reason": row.failure_reason}, ctx)
        raise fail(400, row.failure_reason, success=False, status="failed", available=float(available))

    success, reference, failure = False, None, None
    try:
        status, _, answer = http_post(
            key("MAISHAPAY_API_URL", MAISHAPAY_API) + "/disbursements",
            json.dumps({
                "reference": row.reference, "amount": float(row.amount_net),
                "currency": {"FCFA": "XAF", "FC": "CDF"}.get(row.currency, row.currency),
                "destination_account": row.destination_account, "provider": row.destination_provider,
            }).encode(),
            {"Authorization": f"Bearer {secret}", "Content-Type": "application/json"})
        if status < 300:
            data = json_or_empty(answer)
            success, reference = True, data.get("transaction_id") or data.get("transactionId")
        else:
            failure = f"Erreur prestataire: {answer[:400]}"
    except OSError as error:
        # Réponse perdue : l'argent est peut-être parti. On ne déclare pas l'échec, pour que
        # la somme reste réservée jusqu'à vérification chez MaishaPay.
        row.failure_reason = f"Réponse de MaishaPay perdue ({error}). À vérifier chez MaishaPay."[:400]
        row.save()
        audit(user.id, "WITHDRAWAL_UNCERTAIN", "withdrawal_requests", row.pk, {"reference": row.reference}, ctx)
        raise fail(502, row.failure_reason, success=False, status="processing") from error

    row.status = "completed" if success else "failed"
    row.provider_reference, row.failure_reason, row.processed_at = reference, failure, timezone.now()
    row.save()
    audit(user.id, "WITHDRAWAL_COMPLETED" if success else "WITHDRAWAL_FAILED", "withdrawal_requests", row.pk,
          {"reference": row.reference, "amount_net": row.amount_net, "currency": row.currency,
           "provider_reference": reference}, ctx)
    return {"success": success, "status": row.status, "provider_reference": reference, "error": failure}


# --- Dons ------------------------------------------------------------------------------------
CURRENCIES = {"£": ("GBP", "GBP"), "GBP": ("GBP", "GBP"), "FCFA": ("FCFA", "XAF"), "XAF": ("FCFA", "XAF"),
              "FC": ("FC", "CDF"), "CDF": ("FC", "CDF"), "$": ("USD", "USD"), "USD": ("USD", "USD")}


def payment_channel(method: str, channel: str) -> tuple:
    method, channel = str(method or "").lower(), str(channel or "").strip()
    lowered = channel.lower()
    if "card" in method or "carte" in method or "carte" in lowered or "visa" in lowered:
        return "card", channel or "Visa / Mastercard", "CARD"
    for marker, provider, label in (("airtel", "AIRTEL", "Airtel Money"), ("orange", "ORANGE", "Orange Money"),
                                    ("afri", "AFRIMONEY", "Afrimoney")):
        if marker in lowered:
            return "mobile_money", label, provider
    return "mobile_money", "M-Pesa", "MPESA"


def create_donation_intent(ctx, body: dict):
    donor = ctx.user_id if ctx.user_id and m.Profile.objects.filter(id=ctx.user_id).exists() else None
    amount_cents = cents(body.get("amount"), "Montant invalide")
    if amount_cents <= 0:
        raise fail(400, "Montant invalide")
    found = CURRENCIES.get(str(body.get("currency") or "USD").strip().upper())
    if not found:
        raise fail(400, "Devise non prise en charge (USD, GBP, FCFA, FC).")
    currency, api_currency = found
    method, label, provider = payment_channel(body.get("method"), body.get("payment_channel"))
    phone = str(body.get("donor_phone") or "").strip()[:30]
    if method == "mobile_money" and len(phone) < 6:
        raise fail(400, "Le numéro de téléphone Mobile Money est requis pour le Push USSD.")
    if not donations_per_hour.take(ctx.ip):
        raise fail(429, "Trop de demandes depuis ce réseau. Réessayez plus tard.")
    name = str(body.get("donor_name") or "").strip()[:120]
    email = str(body.get("donor_email") or "").strip()[:200]
    amount = Decimal(amount_cents) / 100
    row = m.Donation.objects.create(
        reference=f"DON-{int(time.time() * 1000):X}-{secrets.token_hex(3).upper()}", donor_id=donor,
        donor_name=name or None, donor_email=email or None, donor_phone=phone or None, amount=amount,
        currency=currency, method=method, payment_channel=label, status="pending")

    public_key, secret_key = key("MAISHAPAY_PUBLIC_KEY"), key("MAISHAPAY_SECRET_KEY")
    checkout = transaction_id = None
    pushed = False
    state = "pending_ussd" if method == "mobile_money" else "checkout_ready"
    if public_key and secret_key:
        common = {
            "gatewayMode": 1, "publicApiKey": public_key, "secretApiKey": secret_key,
            "transactionReference": row.reference, "amount": float(amount), "currency": api_currency,
            "customerFullName": name or "Fidèle EECC", "customerEmailAddress": email or "don@eecc-eglise.org",
        }
        if method == "mobile_money":
            try:
                status, _, answer = http_post(
                    key("MAISHAPAY_REST_URL", MAISHAPAY_REST),
                    json.dumps({**common, "customerPhoneNumber": phone, "chanel": "MOBILEMONEY",
                                "provider": provider, "walletID": phone,
                                "callbackUrl": settings.CONF["public_url"] + "/functions/v1/maishapay-webhook"}).encode(),
                    {"Content-Type": "application/json"})
                if status < 300:
                    data = json_or_empty(answer)
                    pushed, state = True, "ussd_sent"
                    transaction_id = data.get("transactionId") or data.get("transaction_id")
                    checkout = data.get("paymentUrl") or data.get("checkoutUrl")
                else:
                    state = "ussd_fallback_checkout"
            except OSError as error:
                log.warning("MaishaPay USSD : %s", error)
                state = "ussd_fallback_checkout"
        if method == "card" or (not pushed and not checkout):
            url = key("MAISHAPAY_CHECKOUT_URL", MAISHAPAY_CHECKOUT)
            try:
                form = urllib.parse.urlencode({**common, "amount": str(amount),
                                               "customerPhoneNumber": phone or "+243000000000"}).encode()
                status, headers, answer = http_post(
                    url, form, {"Content-Type": "application/x-www-form-urlencoded"}, redirect=False)
                data = json_or_empty(answer)
                checkout = headers.get("location") or data.get("paymentUrl") or data.get("checkoutUrl") or data.get("url")
            except OSError as error:
                log.warning("MaishaPay checkout : %s", error)
            if not checkout:
                checkout = url + "?" + urllib.parse.urlencode(
                    {"transactionReference": row.reference, "amount": str(amount), "currency": api_currency})
    else:
        state = "secrets_not_configured"

    row.checkout_url, row.ussd_status = checkout, state
    row.provider_transaction_id = str(transaction_id) if transaction_id else None
    row.save()
    audit(donor, "DONATION_INTENT_CREATED", "donations", row.pk,
          {"reference": row.reference, "amount": amount, "currency": currency, "method": method,
           "payment_channel": label, "ussd_push_sent": pushed, "status": row.status}, ctx)
    return {"success": True, "ussd_push_sent": pushed, "ussd_status": state, "checkout_url": checkout,
            "donation": {"id": str(row.pk), "reference": row.reference, "amount": amount, "currency": currency,
                         "method": method, "payment_channel": label, "status": row.status}}


def signature_valid(secret: str, raw: bytes, given: str) -> bool:
    if given.startswith("sha256="):
        try:
            signature = base64.b64decode(given[7:], validate=True)
        except ValueError:
            return False
        return hmac.compare_digest(hmac.new(secret.encode(), raw, hashlib.sha256).digest(), signature)
    return hmac.compare_digest(secret.encode(), given.encode())


def maishapay_webhook(request):
    secret = key("MAISHAPAY_WEBHOOK_SECRET")
    if not secret:
        raise fail(500, "Webhook non configuré côté serveur")
    if int(request.META.get("CONTENT_LENGTH") or 0) > 16_000:
        raise fail(413, "Message trop grand")
    raw = request.read(16_001)
    given = request.META.get("HTTP_X_MAISHAPAY_SIGNATURE", "")
    if not given:
        raise fail(401, "Signature webhook manquante")
    if not signature_valid(secret, raw, given):
        raise fail(401, "Signature webhook invalide")
    payload = json_or_empty(raw.decode("utf-8", "replace"))
    reference = payload.get("reference") or payload.get("transactionReference")
    if not reference:
        raise fail(400, "Référence de transaction manquante")
    raw_status = str(payload.get("status") or "").upper()
    target = "pending"
    if raw_status in ("SUCCESS", "COMPLETED", "CONFIRMED", "PAID", "200"):
        target = "confirmed"
    elif raw_status in ("FAILED", "CANCELLED", "DECLINED", "ERROR"):
        target = "failed"
    with transaction.atomic():
        row = m.Donation.objects.filter(reference=str(reference)).first()
        if not row:
            raise fail(404, "Don introuvable")
        # Un don confirmé n'est jamais rétrogradé par une notification tardive ou rejouée.
        if row.status == target or target == "pending" or row.status == "confirmed":
            return {"received": True, "status": row.status, "idempotent": True}
        transaction_id = payload.get("transaction_id") or payload.get("transactionId")
        row.status = target
        row.ussd_status = "confirmed" if target == "confirmed" else "failed"
        if transaction_id:
            row.provider_transaction_id = str(transaction_id)[:200]
        try:
            fee = Decimal(str(payload["fee"]))
            if fee.is_finite() and 0 <= fee <= row.amount:
                row.provider_fee = fee
        except (KeyError, InvalidOperation, ValueError):
            pass
        row.updated_at = timezone.now()
        row.save()
    audit(row.donor_id, "DONATION_CONFIRMED" if target == "confirmed" else "DONATION_FAILED", "donations", row.pk,
          {"reference": row.reference, "amount": row.amount, "currency": row.currency, "status": target})
    return {"received": True, "status": target}


FUNCTIONS = {
    "brevo-send-otp": brevo_send_otp,
    "verify-account-otp": verify_account_otp,
    "create-withdrawal-request": create_withdrawal_request,
    "withdrawal-verify-otp": withdrawal_verify_otp,
    "create-donation-intent": create_donation_intent,
}


def view(request, name: str):
    if request.method != "POST":
        raise fail(405, "Méthode non autorisée")
    if name == "maishapay-webhook":
        return reply(maishapay_webhook(request))
    function = FUNCTIONS.get(name)
    if function is None:
        raise fail(404, "Fonction inconnue")
    ctx = identify(request)
    raw = request.read(32_001)
    if len(raw) > 32_000:
        raise fail(413, "Demande trop grande")
    body = json_or_empty(raw.decode("utf-8", "replace")) if raw else {}
    return reply(function(ctx, body))
