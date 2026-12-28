//! Le direct : encodage en plusieurs qualités, rediffusion, archivage.
//!
//! La régie envoie un seul flux (des morceaux de quelques secondes). Le serveur les enchaîne
//! dans ffmpeg, sert chaque spectateur à la qualité de sa connexion, renvoie le direct vers
//! les autres plateformes, puis garde la vidéo entière.

use crate::config::{Config, Rendition};
use serde_json::{json, Value};
use std::collections::HashSet;
use std::path::{Path, PathBuf};
use std::process::Stdio;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, RwLock};
use std::time::{Duration, Instant};
use tokio::io::{AsyncBufReadExt, AsyncWriteExt, BufReader};
use tokio::process::{Child, Command};
use tokio::sync::{mpsc, oneshot, watch};

/// Après un arrêt, les derniers morceaux en retard n'ouvrent pas un nouveau direct.
const AFTER_STOP: Duration = Duration::from_secs(10);
const STOP_GRACE: Duration = Duration::from_secs(5);

pub enum Order {
    Segment { path: PathBuf, name: String },
    State { live: bool, title: String, speaker: String },
    Stats(oneshot::Sender<Value>),
    Quit(oneshot::Sender<()>),
}

/// Ce que la porte d'entrée a besoin de savoir pour servir la liste de lecture.
#[derive(Clone, Default)]
pub struct View {
    pub session: Option<String>,
    pub healthy: Arc<AtomicBool>,
}

#[derive(Clone)]
pub struct Handle {
    orders: mpsc::UnboundedSender<Order>,
    view: Arc<RwLock<View>>,
}

impl Handle {
    pub fn send(&self, order: Order) {
        let _ = self.orders.send(order);
    }

    pub fn view(&self) -> View {
        self.view.read().unwrap_or_else(|p| p.into_inner()).clone()
    }

    pub async fn stats(&self) -> Value {
        let (tx, rx) = oneshot::channel();
        self.send(Order::Stats(tx));
        rx.await.unwrap_or(Value::Null)
    }

    pub async fn quit(&self) {
        let (tx, rx) = oneshot::channel();
        self.send(Order::Quit(tx));
        let _ = tokio::time::timeout(Duration::from_secs(120), rx).await;
    }
}

/// Appelé quand la vidéo d'un direct est prête (Django la publie comme replay).
pub type Notify = Arc<dyn Fn(String) + Send + Sync>;

pub fn ffmpeg_path(path: &Path) -> String {
    path.to_string_lossy().replace('\\', "/")
}

/// La liste principale : une ligne par qualité, la moyenne d'abord.
pub fn master_playlist(session: &str, renditions: &[Rendition]) -> String {
    let mut order: Vec<&Rendition> = renditions.iter().collect();
    if order.len() > 2 {
        order.swap(0, 1);
    }
    let mut out = String::from("#EXTM3U\n#EXT-X-VERSION:6\n#EXT-X-INDEPENDENT-SEGMENTS\n");
    for r in order {
        let average = (r.video_kbps + r.audio_kbps) * 1000;
        out.push_str(&format!(
            "#EXT-X-STREAM-INF:BANDWIDTH={},AVERAGE-BANDWIDTH={average},RESOLUTION={}x{}\n/live/{session}/{}/index.m3u8\n",
            average * 115 / 100,
            r.width,
            r.height,
            r.name
        ));
    }
    out
}

pub fn ladder_args(config: &Config, folder: &Path) -> Vec<String> {
    let n = config.renditions.len();
    let mut filter = format!("[0:v]split={n}");
    for i in 0..n {
        filter.push_str(&format!("[v{i}]"));
    }
    for (i, r) in config.renditions.iter().enumerate() {
        let (w, h) = (r.width, r.height);
        filter.push_str(&format!(
            ";[v{i}]scale={w}:{h}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1,format=yuv420p[o{i}]"
        ));
    }
    let mut args: Vec<String> = [
        "-hide_banner", "-loglevel", "error", "-nostdin", "-fflags", "+genpts+discardcorrupt",
        "-analyzeduration", "3000000", "-f", "mpegts", "-i", "pipe:0", "-filter_complex",
    ]
    .iter()
    .map(|s| s.to_string())
    .collect();
    args.retain(|a| a != "-nostdin"); // le flux arrive justement par l'entrée standard
    args.push(filter);
    for i in 0..n {
        args.extend(["-map".into(), format!("[o{i}]"), "-map".into(), "0:a:0".into()]);
    }
    let seconds = config.segment_seconds;
    for s in ["-c:v", "libx264", "-preset", "veryfast", "-profile:v", "main", "-sc_threshold", "0"] {
        args.push(s.into());
    }
    args.extend(["-force_key_frames".into(), format!("expr:gte(t,n_forced*{seconds})")]);
    args.extend(["-c:a".into(), "aac".into(), "-ar".into(), "44100".into(), "-ac".into(), "2".into()]);
    for (i, r) in config.renditions.iter().enumerate() {
        let v = r.video_kbps;
        args.extend([
            format!("-b:v:{i}"), format!("{v}k"),
            format!("-maxrate:v:{i}"), format!("{}k", v * 107 / 100),
            format!("-bufsize:v:{i}"), format!("{}k", v * 2),
            format!("-b:a:{i}"), format!("{}k", r.audio_kbps),
        ]);
    }
    let map = config
        .renditions
        .iter()
        .enumerate()
        .map(|(i, r)| format!("v:{i},a:{i},name:{}", r.name))
        .collect::<Vec<_>>()
        .join(" ");
    let out = ffmpeg_path(folder);
    args.extend([
        "-f".into(), "hls".into(),
        "-hls_time".into(), seconds.to_string(),
        "-hls_list_size".into(), "10".into(),
        // « append_list » : si ffmpeg redémarre, la numérotation continue.
        "-hls_flags".into(), "independent_segments+append_list+program_date_time+temp_file".into(),
        "-hls_segment_filename".into(), format!("{out}/%v/seg_%06d.ts"),
        "-var_stream_map".into(), map,
        format!("{out}/%v/index.m3u8"),
    ]);
    args
}

fn log_errors(child: &mut Child, label: String, secret: String) {
    if let Some(errors) = child.stderr.take() {
        tokio::spawn(async move {
            let mut lines = BufReader::new(errors).lines();
            let mut shown = 0u32;
            while let Ok(Some(line)) = lines.next_line().await {
                // Une adresse de rediffusion contient la clé : elle ne va pas au journal.
                let line = if secret.is_empty() { line } else { line.replace(&secret, "***") };
                if shown < 60 {
                    crate::log!("ffmpeg {label} : {line}");
                }
                shown += 1;
            }
        });
    }
}

fn command(ffmpeg: &str) -> Command {
    let mut command = Command::new(ffmpeg);
    command.stdout(Stdio::null()).stderr(Stdio::piped()).kill_on_drop(true);
    command
}

async fn wait_or_kill(mut child: Child, limit: Duration) -> bool {
    match tokio::time::timeout(limit, child.wait()).await {
        Ok(Ok(status)) => status.success(),
        _ => {
            let _ = child.kill().await;
            false
        }
    }
}

/// Nourrit l'encodeur avec les morceaux reçus, et le relance s'il tombe.
async fn encoder(config: Arc<Config>, folder: PathBuf, mut feed: mpsc::UnboundedReceiver<PathBuf>, healthy: Arc<AtomicBool>) {
    for r in &config.renditions {
        let _ = tokio::fs::create_dir_all(folder.join(&r.name)).await;
    }
    let mut waiting: Option<Vec<u8>> = None;
    for attempt in 1..=4 {
        let mut cmd = command(&config.ffmpeg);
        cmd.args(ladder_args(&config, &folder)).stdin(Stdio::piped());
        let mut child = match cmd.spawn() {
            Ok(child) => child,
            Err(error) => {
                crate::log!("encodeur impossible à lancer ({error}) : le direct passe sans conversion");
                break;
            }
        };
        log_errors(&mut child, "encodage".into(), String::new());
        let Some(mut input) = child.stdin.take() else { break };
        healthy.store(true, Ordering::SeqCst);
        loop {
            let data = match waiting.take() {
                Some(data) => data,
                None => match feed.recv().await {
                    Some(path) => match tokio::fs::read(&path).await {
                        Ok(data) => data,
                        Err(_) => continue,
                    },
                    None => {
                        let _ = input.shutdown().await;
                        drop(input);
                        wait_or_kill(child, Duration::from_secs(90)).await;
                        return;
                    }
                },
            };
            let gone = matches!(child.try_wait(), Ok(Some(_)));
            if gone || input.write_all(&data).await.is_err() {
                waiting = Some(data);
                break;
            }
        }
        crate::log!("encodeur arrêté (essai {attempt})");
        tokio::time::sleep(Duration::from_secs(1)).await;
    }
    healthy.store(false, Ordering::SeqCst);
    while feed.recv().await.is_some() {}
}

#[derive(Clone)]
struct Destination {
    name: String,
    url: String,
    key: String,
    vertical: bool,
}

fn destinations(data_dir: &Path) -> Vec<Destination> {
    let text = std::fs::read_to_string(data_dir.join("partners.json")).unwrap_or_default();
    let value: Value = serde_json::from_str(&text).unwrap_or(Value::Null);
    let list = value["restream"].as_array().cloned().unwrap_or_default();
    list.iter()
        .filter(|d| d["enabled"].as_bool().unwrap_or(true))
        .filter_map(|d| {
            let field = |key: &str| d[key].as_str().unwrap_or("").to_owned();
            let out = Destination {
                name: field("name"),
                url: field("url"),
                key: field("key"),
                vertical: d["vertical"].as_bool().unwrap_or(false),
            };
            (!out.url.is_empty()).then_some(out)
        })
        .take(6)
        .collect()
}

fn segments_listed(playlist: &Path) -> usize {
    std::fs::read_to_string(playlist).map(|t| t.matches("#EXTINF").count()).unwrap_or(0)
}

/// Renvoie le direct vers une plateforme (YouTube, Facebook, TikTok…).
async fn restream(
    config: Arc<Config>,
    playlist: PathBuf,
    target: Destination,
    mut ended: watch::Receiver<bool>,
    status: Arc<RwLock<Value>>,
) {
    let url = if target.key.is_empty() {
        target.url.clone()
    } else {
        format!("{}/{}", target.url.trim_end_matches('/'), target.key)
    };
    let report = |running: bool, restarts: u32| {
        status.write().unwrap_or_else(|p| p.into_inner())[&target.name] =
            json!({"running": running, "restarts": restarts});
    };
    let mut restarts = 0u32;
    while !*ended.borrow() && restarts < 40 {
        if segments_listed(&playlist) < 2 {
            tokio::select! {
                _ = tokio::time::sleep(Duration::from_millis(500)) => {}
                _ = ended.changed() => {}
            }
            continue;
        }
        let mut cmd = command(&config.ffmpeg);
        cmd.args(["-hide_banner", "-loglevel", "error", "-re", "-live_start_index", "-2", "-i"])
            .arg(ffmpeg_path(&playlist));
        if target.vertical {
            cmd.args([
                "-vf", "crop=ih*9/16:ih,scale=720:1280,setsar=1", "-c:v", "libx264", "-preset", "veryfast",
                "-b:v", "2500k", "-maxrate", "2700k", "-bufsize", "5000k", "-g", "60", "-c:a", "copy",
            ]);
        } else {
            cmd.args(["-c", "copy"]);
        }
        cmd.args(["-f", "flv", "-y"]).arg(&url).stdin(Stdio::null());
        match cmd.spawn() {
            Ok(mut child) => {
                crate::log!("rediffusion vers {} démarrée", target.name);
                log_errors(&mut child, target.name.clone(), target.key.clone());
                report(true, restarts);
                let finished = tokio::select! {
                    _ = child.wait() => false,
                    _ = ended.changed() => true,
                };
                if finished {
                    // La fin de la liste arrive : ffmpeg envoie ce qui reste puis s'arrête seul.
                    wait_or_kill(child, Duration::from_secs(30)).await;
                    break;
                }
            }
            Err(error) => crate::log!("rediffusion vers {} impossible : {error}", target.name),
        }
        restarts += 1;
        report(false, restarts);
        tokio::select! {
            _ = tokio::time::sleep(Duration::from_secs(5)) => {}
            _ = ended.changed() => {}
        }
    }
    report(false, restarts);
}

struct Session {
    id: String,
    started: u64,
    title: String,
    speaker: String,
    archive: PathBuf,
    live: PathBuf,
    seen: HashSet<String>,
    count: u32,
    last: Instant,
    stop_at: Option<Instant>,
    feed: mpsc::UnboundedSender<PathBuf>,
    encoder: tokio::task::JoinHandle<()>,
    healthy: Arc<AtomicBool>,
    ended: watch::Sender<bool>,
    restreams: Vec<tokio::task::JoinHandle<()>>,
    status: Arc<RwLock<Value>>,
}

fn write_json(path: &Path, value: &Value) {
    let fresh = path.with_extension("json.new");
    if std::fs::write(&fresh, value.to_string()).is_ok() {
        let _ = std::fs::rename(&fresh, path);
    }
}

fn read_json(path: &Path) -> Value {
    std::fs::read_to_string(path).ok().and_then(|t| serde_json::from_str(&t).ok()).unwrap_or_else(|| json!({}))
}

/// Le premier disque (dans l'ordre réglé) qui a encore de la place ; sinon le moins plein.
fn archive_root(config: &Config) -> PathBuf {
    const ROOM: u64 = 10 * 1024 * 1024 * 1024;
    let mut best: Option<(u64, PathBuf)> = None;
    for dir in config.archive_dirs() {
        if std::fs::create_dir_all(&dir).is_err() {
            crate::log!("ATTENTION : {} inaccessible, direct rangé ailleurs", dir.display());
            continue;
        }
        let free = crate::util::free_bytes(&dir).unwrap_or(u64::MAX);
        if free >= ROOM {
            return dir;
        }
        if best.as_ref().is_none_or(|(most, _)| free > *most) {
            best = Some((free, dir));
        }
    }
    // Aucun disque de stockage joignable : le direct passe quand même, sur le disque du système.
    best.map(|(_, dir)| dir).unwrap_or_else(|| config.data_dir.join("archive"))
}

fn start_session(config: &Arc<Config>, title: &str, speaker: &str) -> std::io::Result<Session> {
    let started = crate::util::now();
    let mut id = crate::util::stamp(started);
    let mut extra = 1;
    while config.archive_dirs().iter().any(|d| d.join(&id).exists()) {
        extra += 1;
        id = format!("{}-{extra}", crate::util::stamp(started));
    }
    let archive = archive_root(config).join(&id);
    let live = config.live_dir.join(&id);
    std::fs::create_dir_all(archive.join("source"))?;
    std::fs::create_dir_all(&live)?;
    write_json(&archive.join("session.json"), &json!({
        "started_at": crate::util::iso(started), "title": title, "speaker": speaker, "status": "recording",
    }));
    let healthy = Arc::new(AtomicBool::new(!config.renditions.is_empty()));
    let (feed, inbox) = mpsc::unbounded_channel();
    let task = if config.renditions.is_empty() {
        tokio::spawn(async {})
    } else {
        tokio::spawn(encoder(config.clone(), live.clone(), inbox, healthy.clone()))
    };
    let (ended, watched) = watch::channel(false);
    let status = Arc::new(RwLock::new(json!({})));
    let mut restreams = Vec::new();
    if let Some(top) = config.renditions.first() {
        let playlist = live.join(&top.name).join("index.m3u8");
        for target in destinations(&config.data_dir) {
            restreams.push(tokio::spawn(restream(
                config.clone(), playlist.clone(), target, watched.clone(), status.clone(),
            )));
        }
    }
    crate::log!("direct {id} : début");
    Ok(Session {
        id, started, title: title.into(), speaker: speaker.into(), archive, live, seen: HashSet::new(),
        count: 0, last: Instant::now(), stop_at: None, feed, encoder: task, healthy, ended, restreams, status,
    })
}

fn segment_files(folder: &Path) -> Vec<PathBuf> {
    let mut files: Vec<PathBuf> = std::fs::read_dir(folder)
        .map(|entries| {
            entries
                .filter_map(|e| e.ok().map(|e| e.path()))
                .filter(|p| p.extension().is_some_and(|x| x == "ts"))
                .collect()
        })
        .unwrap_or_default();
    files.sort();
    files
}

/// La durée annoncée par ffmpeg : « Duration: 00:01:02.50, … ».
async fn duration_of(ffmpeg: &str, file: &Path) -> Option<f64> {
    let output = command(ffmpeg).args(["-hide_banner", "-i"]).arg(file).stdin(Stdio::null()).output().await.ok()?;
    parse_duration(&String::from_utf8_lossy(&output.stderr))
}

fn parse_duration(text: &str) -> Option<f64> {
    let clock = text.split("Duration: ").nth(1)?.split(',').next()?.trim();
    let mut parts = clock.split(':').map(|p| p.parse::<f64>().ok());
    Some(parts.next()?? * 3600.0 + parts.next()?? * 60.0 + parts.next()??)
}

/// Assemble la vidéo entière du direct et la déclare.
pub async fn build_replay(config: &Config, id: &str, notify: &Notify) {
    let archive = config.archive_of(id);
    let live = config.live_dir.join(id);
    let mut files = config.renditions.first().map(|r| segment_files(&live.join(&r.name))).unwrap_or_default();
    let source = segment_files(&archive.join("source"));
    // L'encodeur a pu s'arrêter en route : on garde alors ce que la régie a envoyé.
    if files.len() + 2 < source.len() {
        files = source;
    }
    let mut info = read_json(&archive.join("session.json"));
    let ready = if files.is_empty() {
        false
    } else {
        let list = archive.join("list.txt");
        let text: String = files.iter().map(|f| format!("file '{}'\n", ffmpeg_path(f).replace('\'', "'\\''"))).collect();
        let part = archive.join("replay.part.mp4");
        let built = std::fs::write(&list, text).is_ok() && {
            let mut cmd = command(&config.ffmpeg);
            cmd.args(["-hide_banner", "-loglevel", "error", "-y", "-f", "concat", "-safe", "0", "-i"])
                .arg(&list)
                .args(["-c", "copy", "-movflags", "+faststart"])
                .arg(&part)
                .stdin(Stdio::null());
            match cmd.spawn() {
                Ok(mut child) => {
                    log_errors(&mut child, "archive".into(), String::new());
                    wait_or_kill(child, Duration::from_secs(1800)).await
                }
                Err(_) => false,
            }
        };
        let _ = std::fs::remove_file(&list);
        built && std::fs::rename(&part, archive.join("replay.mp4")).is_ok()
    };
    info["ended_at"] = json!(crate::util::iso(crate::util::now()));
    info["status"] = json!(if ready { "ready" } else { "failed" });
    if ready {
        let video = archive.join("replay.mp4");
        info["size_bytes"] = json!(std::fs::metadata(&video).map(|m| m.len()).unwrap_or(0));
        info["duration_seconds"] = json!(duration_of(&config.ffmpeg, &video).await.map(|d| d.round() as u64));
    }
    write_json(&archive.join("session.json"), &info);
    crate::log!("direct {id} : vidéo {}", if ready { "prête" } else { "non assemblée (morceaux conservés)" });
    if ready {
        let _ = std::fs::remove_dir_all(archive.join("source"));
        notify(id.to_owned());
    }
}

async fn finish(config: Arc<Config>, session: Session, notify: Notify) {
    let Session { id, started, title, speaker, archive, live, feed, encoder, ended, restreams, .. } = session;
    write_json(&archive.join("session.json"), &json!({
        "started_at": crate::util::iso(started), "title": title, "speaker": speaker, "status": "processing",
    }));
    drop(feed);
    let _ = encoder.await;
    let _ = ended.send(true);
    for task in restreams {
        let _ = task.await;
    }
    build_replay(&config, &id, &notify).await;
    // Les spectateurs en retard finissent de regarder avant qu'on efface les morceaux.
    tokio::spawn(async move {
        tokio::time::sleep(Duration::from_secs(300)).await;
        if read_json(&archive.join("session.json"))["status"] == "ready" {
            let _ = tokio::fs::remove_dir_all(live).await;
        }
    });
}

/// Après une coupure de courant : termine les directs restés « en cours ».
async fn recover(config: Arc<Config>, notify: Notify) {
    let unfinished: Vec<String> = config
        .archive_dirs()
        .into_iter()
        .filter_map(|d| std::fs::read_dir(d).ok())
        .flatten()
        .filter_map(|e| e.ok())
        .filter(|e| {
            let status = read_json(&e.path().join("session.json"))["status"].clone();
            status == "recording" || status == "processing"
        })
        .filter_map(|e| e.file_name().into_string().ok())
        .collect();
    for id in unfinished {
        crate::log!("direct {id} interrompu : reprise de l'archivage");
        build_replay(&config, &id, &notify).await;
    }
    // Les morceaux temporaires d'un direct archivé (ou supprimé) ne servent plus. Disque
    // absent : on ne sait pas ce qu'il contient, on ne touche à rien.
    if config.archive_dirs().iter().any(|d| !d.is_dir()) {
        return;
    }
    let Ok(folders) = std::fs::read_dir(&config.live_dir) else { return };
    for folder in folders.filter_map(|e| e.ok()) {
        let archive = config.archive_of(&folder.file_name().to_string_lossy());
        if !archive.exists() || read_json(&archive.join("session.json"))["status"] == "ready" {
            let _ = std::fs::remove_dir_all(folder.path());
        }
    }
}

pub fn start(config: Arc<Config>, notify: Notify) -> Handle {
    let (orders, mut inbox) = mpsc::unbounded_channel();
    let view = Arc::new(RwLock::new(View::default()));
    let handle = Handle { orders, view: view.clone() };
    tokio::spawn(recover(config.clone(), notify.clone()));
    tokio::spawn(async move {
        let mut session: Option<Session> = None;
        let mut finishing: Vec<tokio::task::JoinHandle<()>> = Vec::new();
        let mut stopped_at: Option<Instant> = None;
        let (mut title, mut speaker) = (String::new(), String::new());
        let mut tick = tokio::time::interval(Duration::from_secs(1));
        loop {
            let mut close = false;
            let order = tokio::select! {
                order = inbox.recv() => match order { Some(o) => Some(o), None => break },
                _ = tick.tick() => None,
            };
            match order {
                Some(Order::State { live, title: t, speaker: s }) => {
                    (title, speaker) = (t, s);
                    if live {
                        stopped_at = None;
                        if let Some(current) = session.as_mut() {
                            current.stop_at = None;
                            current.title = title.clone();
                            current.speaker = speaker.clone();
                            let mut info = read_json(&current.archive.join("session.json"));
                            info["title"] = json!(title);
                            info["speaker"] = json!(speaker);
                            write_json(&current.archive.join("session.json"), &info);
                        }
                    } else {
                        stopped_at = Some(Instant::now());
                        if let Some(current) = session.as_mut() {
                            current.stop_at = Some(Instant::now() + STOP_GRACE);
                        }
                    }
                }
                Some(Order::Segment { path, name }) => {
                    let late = stopped_at.is_some_and(|at| at.elapsed() < AFTER_STOP);
                    if session.is_none() && !late {
                        match start_session(&config, &title, &speaker) {
                            Ok(new) => {
                                *view.write().unwrap_or_else(|p| p.into_inner()) =
                                    View { session: Some(new.id.clone()), healthy: new.healthy.clone() };
                                session = Some(new);
                            }
                            Err(error) => crate::log!("impossible d'ouvrir l'archive : {error}"),
                        }
                    }
                    if let Some(current) = session.as_mut() {
                        if current.seen.insert(name) {
                            current.count += 1;
                            current.last = Instant::now();
                            let kept = current.archive.join("source").join(format!("{:06}.ts", current.count));
                            match std::fs::copy(&path, &kept) {
                                Ok(_) => {
                                    let _ = current.feed.send(kept);
                                }
                                Err(error) => crate::log!("morceau non archivé : {error}"),
                            }
                        }
                    }
                }
                Some(Order::Stats(reply)) => {
                    let value = match &session {
                        None => json!({"live": null}),
                        Some(s) => json!({"live": {
                            "session": s.id, "started_at": crate::util::iso(s.started), "title": s.title,
                            "segments": s.count, "silent_seconds": s.last.elapsed().as_secs(),
                            "encoding": !s.encoder.is_finished(),
                            "restreams": s.status.read().unwrap_or_else(|p| p.into_inner()).clone(),
                        }}),
                    };
                    let _ = reply.send(value);
                }
                Some(Order::Quit(reply)) => {
                    if let Some(current) = session.take() {
                        finishing.push(tokio::spawn(finish(config.clone(), current, notify.clone())));
                    }
                    for task in finishing.drain(..) {
                        let _ = task.await;
                    }
                    let _ = reply.send(());
                    break;
                }
                None => {
                    if let Some(current) = &session {
                        let idle = current.last.elapsed() > Duration::from_secs(config.live_idle_seconds);
                        close = idle || current.stop_at.is_some_and(|at| Instant::now() >= at);
                    }
                }
            }
            if close {
                if let Some(current) = session.take() {
                    crate::log!("direct {} : fin", current.id);
                    *view.write().unwrap_or_else(|p| p.into_inner()) = View::default();
                    finishing.retain(|t| !t.is_finished());
                    finishing.push(tokio::spawn(finish(config.clone(), current, notify.clone())));
                }
            }
        }
    });
    handle
}

#[cfg(test)]
mod tests {
    use super::*;

    fn renditions() -> Vec<Rendition> {
        [("720p", 1280, 720, 2500), ("480p", 854, 480, 1000), ("360p", 640, 360, 600)]
            .iter()
            .map(|&(n, w, h, v)| Rendition { name: n.into(), width: w, height: h, video_kbps: v, audio_kbps: 96 })
            .collect()
    }

    #[test]
    fn the_master_playlist_points_to_every_quality() {
        let text = master_playlist("abc", &renditions());
        assert_eq!(text.matches("#EXT-X-STREAM-INF").count(), 3);
        assert!(text.find("/live/abc/480p/").unwrap() < text.find("/live/abc/720p/").unwrap());
    }
}
