//! Journal : à l'écran et dans data/logs/gateway.log (le seul visible sous le planificateur).

use std::io::Write;
use std::path::PathBuf;
use std::sync::OnceLock;

static FILE: OnceLock<PathBuf> = OnceLock::new();

pub fn init(data_dir: &std::path::Path) {
    let folder = data_dir.join("logs");
    let _ = std::fs::create_dir_all(&folder);
    let _ = FILE.set(folder.join("gateway.log"));
}

pub fn line(message: String) {
    let text = format!("{} {}", crate::util::iso(crate::util::now()), message);
    eprintln!("{text}");
    let Some(path) = FILE.get() else { return };
    if std::fs::metadata(path).map(|m| m.len() > 5_000_000).unwrap_or(false) {
        let _ = std::fs::rename(path, path.with_extension("old.log"));
    }
    if let Ok(mut file) = std::fs::OpenOptions::new().create(true).append(true).open(path) {
        let _ = writeln!(file, "{text}");
    }
}

#[macro_export]
macro_rules! log {
    ($($arg:tt)*) => { $crate::logs::line(format!($($arg)*)) };
}
