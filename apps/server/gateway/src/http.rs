//! La porte d'entrée : seule partie du serveur joignable depuis l'extérieur.

use crate::config::Config;
use crate::defense::{self, Defense};
use crate::files::{self, Body};
use crate::{live, realtime, util};
use bytes::Bytes;
use http_body_util::{combinators::UnsyncBoxBody, BodyExt, Full, Limited};
use hyper::body::Incoming;
use hyper::header::{self, HeaderMap, HeaderName, HeaderValue};
use hyper::server::conn::http1;
use hyper::service::service_fn;
use hyper::{Method, Request, Response, StatusCode};
use hyper_util::client::legacy::{connect::HttpConnector, Client};
use hyper_util::rt::{TokioExecutor, TokioIo, TokioTimer};
use serde_json::{json, Value};
use sha2::{Digest, Sha256};
use std::collections::HashMap;
use std::convert::Infallible;
use std::io;
use std::net::IpAddr;
use std::sync::atomic::{AtomicU64, AtomicUsize, Ordering};
use std::sync::{Arc, Mutex, RwLock};
use std::time::Duration;
use tokio::io::{AsyncRead, AsyncWrite};
use tokio::net::TcpListener;
use tokio::sync::broadcast;
use tokio_tungstenite::tungstenite::handshake::derive_accept_key;
use tokio_tungstenite::tungstenite::protocol::{Role, WebSocketConfig};
use tokio_tungstenite::WebSocketStream;

type ProxyBody = UnsyncBoxBody<Bytes, hyper::Error>;
type Backend = Client<HttpConnector, ProxyBody>;

const MAX_SOCKETS: usize = 20_000;
const MAX_PER_ADDRESS: u32 = 600;
const UPLOAD_LIMIT: u64 = 5 * 1024 * 1024 * 1024;
const BODY_LIMIT: u64 = 2 * 1024 * 1024;
const PROGRAM_PLAYLIST: &str = "/storage/v1/object/public/live/program/index.m3u8";
const API: [&str; 6] = ["/auth/v1/", "/rest/v1/", "/functions/v1/", "/storage/v1/", "/admin/v1/", "/eecc/"];

struct App {
    config: Arc<Config>,
    defense: Defense,
    hub: broadcast::Sender<Arc<Value>>,
    live: live::Handle,
    backend: Backend,
    sockets: AtomicUsize,
    requests: AtomicU64,
    open: Mutex<HashMap<IpAddr, u32>>,
}

fn header_text<'a>(headers: &'a HeaderMap, name: &str) -> Option<&'a str> {
    headers.get(name).and_then(|v| v.to_str().ok())
}

fn set(headers: &mut HeaderMap, name: &'static str, value: &str) {
    if let Ok(value) = HeaderValue::from_str(value) {
        headers.insert(HeaderName::from_static(name), value);
    }
}

fn common_headers(headers: &mut HeaderMap, secure: bool) {
    set(headers, "x-content-type-options", "nosniff");
    set(headers, "referrer-policy", "no-referrer");
    set(headers, "x-frame-options", "DENY");
    if secure {
        set(headers, "strict-transport-security", "max-age=31536000");
    }
    // Aucune témoin de connexion (cookie) n'est utilisé : ouvrir l'accès aux autres sites
    // ne leur donne rien sans la clé et le jeton.
    set(headers, "access-control-allow-origin", "*");
    set(headers, "access-control-allow-methods", "GET, HEAD, POST, PUT, PATCH, DELETE, OPTIONS");
    set(
        headers,
        "access-control-allow-headers",
        "authorization, apikey, content-type, x-client-info, prefer, accept-profile, content-profile, range, x-upsert, x-studio-secret, x-supabase-api-version",
    );
    set(headers, "access-control-expose-headers", "content-range, content-length, accept-ranges");
}

fn redirect(location: &str, status: StatusCode) -> Response<Body> {
    let mut response = files::text(status, "");
    set(response.headers_mut(), "location", location);
    response
}

fn is_studio(app: &App, headers: &HeaderMap) -> bool {
    let Some(secret) = header_text(headers, "x-studio-secret") else { return false };
    if secret.len() < 16 || app.config.studio_secret_sha256.is_empty() {
        return false;
    }
    let digest: String = Sha256::digest(secret.as_bytes()).iter().map(|b| format!("{b:02x}")).collect();
    util::same(&digest, &app.config.studio_secret_sha256)
}

fn known_key(app: &App, key: &str) -> bool {
    util::same(key, &app.config.anon_key) || util::same(key, &app.config.service_key)
}

async fn static_file(root: &std::path::Path, parts: &[String], method: &Method, range: Option<&str>, cache: &str) -> Response<Body> {
    let path = parts.iter().fold(root.to_path_buf(), |p, part| p.join(part));
    let kind = util::content_type(parts.last().map(String::as_str).unwrap_or(""));
    files::send(&path, method, range, kind, cache).await
}

fn ladder_ready(app: &App, session: &str) -> bool {
    !app.config.renditions.is_empty()
        && app.config.renditions.iter().all(|r| {
            let playlist = app.config.live_dir.join(session).join(&r.name).join("index.m3u8");
            std::fs::read_to_string(playlist).is_ok_and(|t| t.contains("#EXTINF"))
        })
}

/// L'adresse que lisent les applications : la liste multi-qualités pendant le direct,
/// sinon (ou si l'encodeur ne marche pas) le flux de la régie tel quel.
async fn program_playlist(app: &App, method: &Method) -> Response<Body> {
    let view = app.live.view();
    if let Some(session) = view.session {
        for _ in 0..60 {
            if !view.healthy.load(Ordering::SeqCst) {
                break;
            }
            if ladder_ready(app, &session) {
                let text = live::master_playlist(&session, &app.config.renditions);
                let body = if method == Method::HEAD { files::empty() } else { files::full(text) };
                let mut response = Response::new(body);
                set(response.headers_mut(), "content-type", "application/vnd.apple.mpegurl");
                set(response.headers_mut(), "cache-control", "no-cache");
                return response;
            }
            tokio::time::sleep(Duration::from_millis(250)).await;
        }
    }
    let raw = app.config.files_dir.join("live").join("program").join("index.m3u8");
    files::send(&raw, method, None, "application/vnd.apple.mpegurl", "no-cache").await
}

async fn console_file(app: &App, rest: &str, method: &Method, headers: &HeaderMap) -> Response<Body> {
    let asked = if rest.is_empty() { "index.html" } else { rest };
    let Some(mut parts) = util::safe_parts(asked) else { return files::text(StatusCode::NOT_FOUND, "Not found") };
    let at = |parts: &[String]| parts.iter().fold(app.config.console_dir.clone(), |p, part| p.join(part));
    if !at(&parts).is_file() && !parts.last().is_some_and(|p| p.contains('.')) {
        parts = vec!["index.html".into()];
    }
    let path = at(&parts);
    let Ok(meta) = std::fs::metadata(&path) else {
        return files::text(StatusCode::NOT_FOUND, "La console n'est pas installée sur ce serveur.");
    };
    // Le navigateur ne retélécharge que ce qui a changé.
    let changed = meta.modified().ok().and_then(|t| t.duration_since(std::time::UNIX_EPOCH).ok());
    let tag = format!("\"{:x}-{:x}\"", changed.map(|d| d.as_secs()).unwrap_or(0), meta.len());
    if header_text(headers, "if-none-match") == Some(tag.as_str()) {
        let mut response = files::text(StatusCode::NOT_MODIFIED, "");
        set(response.headers_mut(), "etag", &tag);
        return response;
    }
    let kind = util::console_type(parts.last().map(String::as_str).unwrap_or(""));
    let mut response = files::send(&path, method, None, kind, "no-cache").await;
    set(response.headers_mut(), "etag", &tag);
    response
}

async fn websocket(app: Arc<App>, mut request: Request<Incoming>, ip: IpAddr) -> Response<Body> {
    let upgrade = header_text(request.headers(), "upgrade").is_some_and(|v| v.eq_ignore_ascii_case("websocket"));
    let Some(accept) = header_text(request.headers(), "sec-websocket-key").map(|k| derive_accept_key(k.as_bytes()))
    else {
        return files::text(StatusCode::BAD_REQUEST, "Bad request");
    };
    if !upgrade {
        return files::text(StatusCode::BAD_REQUEST, "Bad request");
    }
    let key = request
        .uri()
        .query()
        .unwrap_or("")
        .split('&')
        .find_map(|p| p.strip_prefix("apikey="))
        .and_then(util::percent_decode)
        .unwrap_or_default();
    if !known_key(&app, &key) {
        app.defense.bad_key(ip, &key, util::now());
        return files::text(StatusCode::UNAUTHORIZED, "Invalid API key");
    }
    if app.sockets.load(Ordering::SeqCst) >= MAX_SOCKETS {
        return files::text(StatusCode::SERVICE_UNAVAILABLE, "Too many connections");
    }
    let changes = app.hub.subscribe();
    tokio::spawn(async move {
        let Ok(upgraded) = hyper::upgrade::on(&mut request).await else { return };
        let limits = WebSocketConfig {
            max_message_size: Some(64 * 1024),
            max_frame_size: Some(64 * 1024),
            ..Default::default()
        };
        let socket = WebSocketStream::from_raw_socket(TokioIo::new(upgraded), Role::Server, Some(limits)).await;
        app.sockets.fetch_add(1, Ordering::SeqCst);
        realtime::serve(socket, changes).await;
        app.sockets.fetch_sub(1, Ordering::SeqCst);
    });
    let mut response = files::text(StatusCode::SWITCHING_PROTOCOLS, "");
    response.headers_mut().remove(header::CONTENT_TYPE);
    set(response.headers_mut(), "upgrade", "websocket");
    set(response.headers_mut(), "connection", "Upgrade");
    set(response.headers_mut(), "sec-websocket-accept", &accept);
    response
}

/// Transmet une demande à Django, sur ce même PC.
async fn forward(app: &App, request: Request<Incoming>, ip: IpAddr, secure: bool, limit: Duration) -> Response<Body> {
    let (mut head, body) = request.into_parts();
    let target = head.uri.path_and_query().map(|p| p.as_str()).unwrap_or("/");
    let Ok(uri) = format!("http://127.0.0.1:{}{target}", app.config.django_port).parse() else {
        return files::text(StatusCode::BAD_REQUEST, "Bad request");
    };
    head.uri = uri;
    head.version = hyper::Version::HTTP_11;
    // Ce que le client prétend sur sa propre adresse n'est jamais transmis.
    for name in [
        "connection", "keep-alive", "proxy-connection", "te", "trailer", "transfer-encoding", "upgrade",
        "expect", "forwarded", "x-forwarded-for", "x-forwarded-host", "x-forwarded-proto", "x-real-ip",
        "x-eecc-internal",
    ] {
        head.headers.remove(name);
    }
    set(&mut head.headers, "host", &format!("127.0.0.1:{}", app.config.django_port));
    set(&mut head.headers, "x-forwarded-for", &ip.to_string());
    set(&mut head.headers, "x-forwarded-proto", if secure { "https" } else { "http" });
    let request = Request::from_parts(head, body.boxed_unsync());
    match tokio::time::timeout(limit, app.backend.request(request)).await {
        Ok(Ok(response)) => {
            let (mut head, body) = response.into_parts();
            for name in ["connection", "keep-alive", "transfer-encoding", "server"] {
                head.headers.remove(name);
            }
            Response::from_parts(head, body.map_err(io::Error::other).boxed_unsync())
        }
        Ok(Err(error)) => {
            crate::log!("Django ne répond pas : {error}");
            files::json(StatusCode::BAD_GATEWAY, &json!({"message": "Service momentanément indisponible", "error": "bad_gateway"}))
        }
        Err(_) => files::json(StatusCode::GATEWAY_TIMEOUT, &json!({"message": "Délai dépassé", "error": "timeout"})),
    }
}

async fn api(app: &App, request: Request<Incoming>, ip: IpAddr, secure: bool, studio: bool) -> Response<Body> {
    let now = util::now();
    if !studio && !app.defense.count_api(ip, now) {
        let mut response = files::json(
            StatusCode::TOO_MANY_REQUESTS,
            &json!({"message": "Trop de demandes, patientez une minute.", "error": "too_many_requests"}),
        );
        set(response.headers_mut(), "retry-after", "60");
        return response;
    }
    if let Some(key) = header_text(request.headers(), "apikey") {
        if !known_key(app, key) {
            app.defense.bad_key(ip, key, now);
        }
    }
    let path = request.uri().path();
    let upload = matches!(*request.method(), Method::POST | Method::PUT)
        && path.starts_with("/storage/v1/object/")
        && !path.starts_with("/storage/v1/object/list/");
    let length = header_text(request.headers(), "content-length").and_then(|v| v.parse::<u64>().ok()).unwrap_or(0);
    let allowed = if upload { UPLOAD_LIMIT } else { BODY_LIMIT };
    if length > allowed {
        return files::json(StatusCode::PAYLOAD_TOO_LARGE, &json!({"message": "Demande trop grande", "error": "too_large"}));
    }
    // Un gros fichier sur une connexion lente peut prendre des heures.
    let limit = Duration::from_secs(if upload { 6 * 3600 } else { 120 });
    forward(app, request, ip, secure, limit).await
}

async fn route(app: Arc<App>, request: Request<Incoming>, ip: IpAddr, secure: bool) -> Response<Body> {
    let path = request.uri().path().to_owned();
    let target = request.uri().path_and_query().map(|p| p.as_str().to_owned()).unwrap_or_else(|| path.clone());
    let studio = is_studio(&app, request.headers());
    if !studio && !app.defense.allows(ip, &target, util::now()) {
        return files::text(StatusCode::FORBIDDEN, "Forbidden");
    }
    let method = request.method().clone();
    let range = header_text(request.headers(), "range").map(str::to_owned);
    let missing = || files::text(StatusCode::NOT_FOUND, "Not found");

    // Preuve demandée par le fournisseur du certificat HTTPS.
    if let Some(token) = path.strip_prefix("/.well-known/acme-challenge/") {
        if token.is_empty() || !token.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'-' || b == b'_') {
            return missing();
        }
        // « webroot » de win-acme : data/webroot.
        let file = app.config.data_dir.join("webroot").join(".well-known").join("acme-challenge").join(token);
        return files::send(&file, &method, None, "text/plain", "no-store").await;
    }
    let https = app.config.https_port != 0 && app.config.public_url.starts_with("https://");
    if https && !secure && !ip.is_loopback() {
        let location = format!("{}{target}", app.config.public_url.trim_end_matches('/'));
        return redirect(&location, StatusCode::PERMANENT_REDIRECT);
    }
    if method == Method::OPTIONS {
        let mut response = files::text(StatusCode::NO_CONTENT, "");
        set(response.headers_mut(), "access-control-max-age", "86400");
        return response;
    }
    if path == "/health" {
        return files::json(StatusCode::OK, &json!({"ok": true}));
    }
    if path == "/realtime/v1/websocket" {
        return websocket(app, request, ip).await;
    }
    if method == Method::GET || method == Method::HEAD {
        let range = range.as_deref();
        if path == PROGRAM_PLAYLIST {
            return program_playlist(&app, &method).await;
        }
        if let Some(rest) = path.strip_prefix("/storage/v1/object/public/") {
            let Some(parts) = util::safe_parts(rest).filter(|p| p.len() >= 2) else { return missing() };
            let cache = match (parts[0].as_str(), rest.ends_with(".m3u8")) {
                ("live", true) => "no-cache",
                ("live", false) => "public, max-age=60",
                _ => "public, max-age=3600",
            };
            return static_file(&app.config.files_dir, &parts, &method, range, cache).await;
        }
        if let Some(rest) = path.strip_prefix("/live/") {
            let Some(parts) = util::safe_parts(rest).filter(|p| p.len() == 3) else { return missing() };
            let cache = if parts[2].ends_with(".m3u8") { "no-cache" } else if parts[2].ends_with(".ts") { "public, max-age=300" } else { return missing() };
            return static_file(&app.config.live_dir, &parts, &method, range, cache).await;
        }
        if let Some(rest) = path.strip_prefix("/archive/") {
            let Some(parts) = util::safe_parts(rest).filter(|p| p.len() == 2 && p[1] == "replay.mp4") else { return missing() };
            // Un direct masqué dans la console n'est plus lisible, même avec son adresse.
            let root = app.config.archive_dirs().into_iter().find(|d| d.join(&parts[0]).join("public").is_file());
            let Some(root) = root else { return missing() };
            return static_file(&root, &parts, &method, range, "public, max-age=600").await;
        }
        if path == "/" || path == "/console" {
            return redirect("/console/", StatusCode::TEMPORARY_REDIRECT);
        }
        if let Some(rest) = path.strip_prefix("/console/") {
            return console_file(&app, rest, &method, request.headers()).await;
        }
    }
    if API.iter().any(|prefix| path.starts_with(prefix)) {
        return api(&app, request, ip, secure, studio).await;
    }
    missing()
}

/// Ce que Django demande à la passerelle, sur une porte réservée à ce PC.
async fn internal(app: Arc<App>, request: Request<Incoming>) -> Response<Body> {
    let given = header_text(request.headers(), "x-eecc-internal").unwrap_or("");
    if !util::same(given, &app.config.internal_secret) {
        return files::text(StatusCode::NOT_FOUND, "Not found");
    }
    let method = request.method().clone();
    let path = request.uri().path().to_owned();
    let body = match Limited::new(request.into_body(), 1024 * 1024).collect().await {
        Ok(body) => serde_json::from_slice::<Value>(&body.to_bytes()).unwrap_or(Value::Null),
        Err(_) => return files::text(StatusCode::PAYLOAD_TOO_LARGE, "Too large"),
    };
    let text = |key: &str| body[key].as_str().unwrap_or("").to_owned();
    let ok = || files::json(StatusCode::OK, &json!({"ok": true}));
    match (method.as_str(), path.as_str()) {
        ("POST", "/publish") => {
            let _ = app.hub.send(Arc::new(body));
            ok()
        }
        ("POST", "/live/state") => {
            app.live.send(live::Order::State {
                live: body["live"].as_bool().unwrap_or(false),
                title: text("title"),
                speaker: text("speaker"),
            });
            ok()
        }
        ("POST", "/live/segment") => {
            let allowed = app.config.files_dir.join("live").canonicalize();
            match (std::path::Path::new(&text("path")).canonicalize(), allowed) {
                (Ok(file), Ok(folder)) if file.starts_with(&folder) => {
                    app.live.send(live::Order::Segment { path: file, name: text("name") });
                    ok()
                }
                _ => files::text(StatusCode::BAD_REQUEST, "Unknown segment"),
            }
        }
        ("GET", "/stats") => {
            let mut stats = app.live.stats().await;
            stats["viewers_connected"] = json!(app.sockets.load(Ordering::SeqCst));
            stats["requests"] = json!(app.requests.load(Ordering::SeqCst));
            stats["banned"] = json!(app.defense.list(util::now()).len());
            files::json(StatusCode::OK, &stats)
        }
        ("GET", "/bans") => files::json(StatusCode::OK, &Value::Array(app.defense.list(util::now()))),
        ("DELETE", "/bans") => {
            app.defense.clear();
            files::json(StatusCode::OK, &json!([]))
        }
        _ => files::text(StatusCode::NOT_FOUND, "Not found"),
    }
}

async fn connection<S>(app: Arc<App>, stream: S, ip: IpAddr, secure: bool, private: bool)
where
    S: AsyncRead + AsyncWrite + Unpin + Send + 'static,
{
    let service = service_fn(move |request: Request<Incoming>| {
        let app = app.clone();
        async move {
            let response = if private {
                internal(app, request).await
            } else {
                app.requests.fetch_add(1, Ordering::Relaxed);
                let mut response = route(app, request, ip, secure).await;
                if response.status() != StatusCode::SWITCHING_PROTOCOLS {
                    common_headers(response.headers_mut(), secure);
                }
                response
            };
            Ok::<_, Infallible>(response)
        }
    });
    let mut builder = http1::Builder::new();
    builder.timer(TokioTimer::new()).header_read_timeout(Duration::from_secs(30));
    let _ = builder.serve_connection(TokioIo::new(stream), service).with_upgrades().await;
}

struct Slot {
    app: Arc<App>,
    ip: IpAddr,
}

impl Drop for Slot {
    fn drop(&mut self) {
        let mut open = self.app.open.lock().unwrap_or_else(|p| p.into_inner());
        if let Some(count) = open.get_mut(&self.ip) {
            *count -= 1;
            if *count == 0 {
                open.remove(&self.ip);
            }
        }
    }
}

/// Une seule adresse ne peut pas accaparer toutes les connexions.
fn take_slot(app: &Arc<App>, ip: IpAddr) -> Option<Slot> {
    let mut open = app.open.lock().unwrap_or_else(|p| p.into_inner());
    let count = open.entry(ip).or_insert(0);
    if *count >= MAX_PER_ADDRESS && !defense::trusted(ip) {
        return None;
    }
    *count += 1;
    Some(Slot { app: app.clone(), ip })
}

type Tls = Arc<RwLock<tokio_native_tls::TlsAcceptor>>;

async fn accept(app: Arc<App>, listener: TcpListener, tls: Option<Tls>, private: bool) {
    loop {
        let (stream, peer) = match listener.accept().await {
            Ok(found) => found,
            Err(error) => {
                crate::log!("connexion refusée par le système : {error}");
                tokio::time::sleep(Duration::from_millis(200)).await;
                continue;
            }
        };
        let ip = peer.ip().to_canonical();
        let Some(slot) = take_slot(&app, ip) else { continue };
        let _ = stream.set_nodelay(true);
        let (app, tls) = (app.clone(), tls.clone());
        tokio::spawn(async move {
            let _slot = slot;
            match tls {
                Some(tls) => {
                    let acceptor = tls.read().unwrap_or_else(|p| p.into_inner()).clone();
                    if let Ok(Ok(secured)) = tokio::time::timeout(Duration::from_secs(20), acceptor.accept(stream)).await {
                        connection(app, secured, ip, true, private).await;
                    }
                }
                None => connection(app, stream, ip, false, private).await,
            }
        });
    }
}

fn acceptor(config: &Config) -> Result<tokio_native_tls::TlsAcceptor, String> {
    let read = |path: &str| std::fs::read(path).map_err(|e| format!("{path} : {e}"));
    let certificate = read(&config.tls_cert)?;
    let lower = config.tls_cert.to_ascii_lowercase();
    let identity = if lower.ends_with(".pfx") || lower.ends_with(".p12") {
        native_tls::Identity::from_pkcs12(&certificate, &config.tls_password)
    } else {
        native_tls::Identity::from_pkcs8(&certificate, &read(&config.tls_key)?)
    }
    .map_err(|e| format!("certificat illisible : {e}"))?;
    let mut builder = native_tls::TlsAcceptor::builder(identity);
    builder.min_protocol_version(Some(native_tls::Protocol::Tlsv12));
    builder.build().map(Into::into).map_err(|e| format!("HTTPS impossible : {e}"))
}

/// Recharge le certificat quand il est renouvelé, sans couper le serveur.
async fn watch_certificate(config: Arc<Config>, tls: Tls) {
    let modified = || std::fs::metadata(&config.tls_cert).and_then(|m| m.modified()).ok();
    let mut seen = modified();
    loop {
        tokio::time::sleep(Duration::from_secs(600)).await;
        let now = modified();
        if now != seen {
            match acceptor(&config) {
                Ok(fresh) => {
                    *tls.write().unwrap_or_else(|p| p.into_inner()) = fresh;
                    seen = now;
                    crate::log!("certificat rechargé");
                }
                Err(error) => crate::log!("{error}"),
            }
        }
    }
}

fn notify_django(config: Arc<Config>, backend: Backend) -> live::Notify {
    Arc::new(move |session: String| {
        let (config, backend) = (config.clone(), backend.clone());
        tokio::spawn(async move {
            for _ in 0..5 {
                let body = Full::new(Bytes::from(json!({"session_id": session}).to_string()))
                    .map_err(|never| match never {})
                    .boxed_unsync();
                let request = Request::post(format!("http://127.0.0.1:{}/internal/replay", config.django_port))
                    .header("host", format!("127.0.0.1:{}", config.django_port))
                    .header("content-type", "application/json")
                    .header("x-eecc-internal", &config.internal_secret)
                    .body(body);
                let Ok(request) = request else { return };
                if backend.request(request).await.is_ok_and(|r| r.status().is_success()) {
                    return;
                }
                tokio::time::sleep(Duration::from_secs(20)).await;
            }
            crate::log!("direct {session} : Django n'a pas pu être prévenu, publiez-le depuis la console");
        });
    })
}

async fn listen(address: &str, port: u16) -> Result<TcpListener, String> {
    TcpListener::bind((address, port)).await.map_err(|e| format!("port {port} indisponible : {e}"))
}

pub async fn run(config: Config) -> Result<(), String> {
    let config = Arc::new(config);
    std::fs::create_dir_all(&config.live_dir).map_err(|e| format!("{} : {e}", config.live_dir.display()))?;
    // Un disque de stockage débranché ne doit pas empêcher tout le serveur de démarrer.
    for folder in config.archive_dirs().into_iter().chain([config.files_dir.join("live")]) {
        if let Err(e) = std::fs::create_dir_all(&folder) {
            crate::log!("ATTENTION : {} inaccessible ({e}). Le disque est-il branché ?", folder.display());
        }
    }
    let backend: Backend = Client::builder(TokioExecutor::new())
        .pool_idle_timeout(Duration::from_secs(5))
        .pool_timer(TokioTimer::new())
        .build(HttpConnector::new());
    let app = Arc::new(App {
        defense: Defense::new(Some(config.data_dir.join("bans.json"))),
        hub: broadcast::channel(2048).0,
        live: live::start(config.clone(), notify_django(config.clone(), backend.clone())),
        backend,
        sockets: AtomicUsize::new(0),
        requests: AtomicU64::new(0),
        open: Mutex::new(HashMap::new()),
        config: config.clone(),
    });

    let private = listen("127.0.0.1", config.internal_port).await?;
    let public = listen(&config.bind, config.http_port).await?;
    let mut tasks = vec![
        tokio::spawn(accept(app.clone(), private, None, true)),
        tokio::spawn(accept(app.clone(), public, None, false)),
    ];
    if config.https_port != 0 && !config.tls_cert.is_empty() {
        let tls: Tls = Arc::new(RwLock::new(acceptor(&config)?));
        let secure = listen(&config.bind, config.https_port).await?;
        tasks.push(tokio::spawn(accept(app.clone(), secure, Some(tls.clone()), false)));
        tasks.push(tokio::spawn(watch_certificate(config.clone(), tls)));
        crate::log!("HTTPS sur le port {}", config.https_port);
    }
    crate::log!("serveur ouvert sur le port {} — données : {}", config.http_port, config.data_dir.display());
    let _ = tokio::signal::ctrl_c().await;
    crate::log!("arrêt demandé : fin du direct en cours");
    app.live.quit().await;
    for task in tasks {
        task.abort();
    }
    Ok(())
}
