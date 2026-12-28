//! Les réglages écrits par Django dans data/config.json.

use serde::Deserialize;
use std::path::PathBuf;

#[derive(Clone, Debug, Default, Deserialize)]
pub struct Rendition {
    pub name: String,
    pub width: u32,
    pub height: u32,
    pub video_kbps: u32,
    pub audio_kbps: u32,
}

#[derive(Clone, Debug, Default, Deserialize)]
#[serde(default)]
pub struct Config {
    pub anon_key: String,
    pub service_key: String,
    pub internal_secret: String,
    pub studio_secret_sha256: String,
    pub public_url: String,
    pub bind: String,
    pub http_port: u16,
    pub https_port: u16,
    pub tls_cert: String,
    pub tls_key: String,
    pub tls_password: String,
    pub django_port: u16,
    pub internal_port: u16,
    pub ffmpeg: String,
    pub renditions: Vec<Rendition>,
    pub segment_seconds: u32,
    pub live_idle_seconds: u64,
    pub files_dir: PathBuf,
    pub live_dir: PathBuf,
    pub archive_dir: PathBuf,
    pub extra_archive_dirs: Vec<PathBuf>,
    pub console_dir: PathBuf,
    #[serde(skip)]
    pub data_dir: PathBuf,
}

impl Config {
    /// Le dossier principal des directs, puis ceux des autres disques.
    pub fn archive_dirs(&self) -> Vec<PathBuf> {
        let mut found: Vec<PathBuf> = Vec::new();
        // Le dossier de secours (disque du système) ne compte que s'il a servi.
        let spare = Some(self.data_dir.join("archive")).filter(|p| p.is_dir());
        for path in std::iter::once(self.archive_dir.clone()).chain(self.extra_archive_dirs.iter().cloned()).chain(spare) {
            if !path.as_os_str().is_empty() && !found.contains(&path) {
                found.push(path);
            }
        }
        found
    }

    /// Là où ce direct est rangé ; le dossier principal s'il n'existe encore nulle part.
    pub fn archive_of(&self, id: &str) -> PathBuf {
        let found = self.archive_dirs().into_iter().map(|d| d.join(id)).find(|p| p.is_dir());
        found.unwrap_or_else(|| self.archive_dir.join(id))
    }
}

/// EECC_DATA, sinon le premier dossier « data » trouvé en remontant depuis le programme.
pub fn data_dir() -> PathBuf {
    if let Some(dir) = std::env::var_os("EECC_DATA").filter(|v| !v.is_empty()) {
        return PathBuf::from(dir);
    }
    let exe = std::env::current_exe().unwrap_or_default();
    for folder in exe.ancestors().skip(1).take(5) {
        let data = folder.join("data");
        if data.join("config.json").is_file() {
            return data;
        }
    }
    PathBuf::from("data")
}

pub fn load() -> Result<Config, String> {
    let data = data_dir();
    let file = data.join("config.json");
    let text = std::fs::read_to_string(&file)
        .map_err(|e| format!("{} illisible ({e}). Lancez « manage.py eecc setup ».", file.display()))?;
    let mut config: Config = serde_json::from_str(text.trim_start_matches('\u{feff}'))
        .map_err(|e| format!("{} : {e}", file.display()))?;
    config.data_dir = data;
    if config.anon_key.len() < 16 || config.internal_secret.len() < 16 {
        return Err("Clés manquantes dans config.json.".into());
    }
    if config.http_port == 0 {
        config.http_port = 8080;
    }
    if config.django_port == 0 {
        config.django_port = 8090;
    }
    if config.internal_port == 0 {
        config.internal_port = 8091;
    }
    if config.bind.is_empty() {
        config.bind = "0.0.0.0".into();
    }
    if config.ffmpeg.is_empty() {
        config.ffmpeg = "ffmpeg".into();
    }
    if config.segment_seconds == 0 {
        config.segment_seconds = 2;
    }
    if config.live_idle_seconds == 0 {
        config.live_idle_seconds = 120;
    }
    Ok(config)
}
