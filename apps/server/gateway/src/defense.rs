//! Défense de la porte d'entrée : pièges, injections, essais de clés, déluge de demandes.
//!
//! Les opérateurs mobiles font sortir beaucoup de fidèles par la même adresse : on ne bannit
//! que sur un comportement d'attaque net, et un simple excès de demandes ne fait que ralentir.

use serde::{Deserialize, Serialize};
use std::collections::{HashMap, HashSet};
use std::net::IpAddr;
use std::path::PathBuf;
use std::sync::Mutex;

pub const API_PER_MINUTE: u32 = 3000;
const BAD_KEYS: usize = 5;
const BAD_KEY_WINDOW: u64 = 600;
const DAY: u64 = 86_400;

const TRAPS: [&str; 13] = [
    "/.env", "/.git", "/.aws", "/.ssh", "/wp-login", "/wp-admin", "/wp-content", "/xmlrpc.php",
    "/phpmyadmin", "/cgi-bin", "/vendor/phpunit", "/actuator", "/server-status",
];
const INJECTIONS: [&str; 9] = [
    "union select", "union all select", "<script", "../", "xp_cmdshell", "etc/passwd", "${jndi:",
    "sleep(", "information_schema",
];

#[derive(Clone, Serialize, Deserialize)]
pub struct Ban {
    pub until: u64,
    pub count: u32,
    pub reason: String,
}

#[derive(Default)]
struct State {
    bans: HashMap<IpAddr, Ban>,
    hits: HashMap<IpAddr, (u64, u32)>,
    bad_keys: HashMap<IpAddr, (u64, HashSet<String>)>,
}

pub struct Defense {
    state: Mutex<State>,
    file: Option<PathBuf>,
}

/// Le serveur lui-même et son réseau privé ne sont jamais bloqués.
pub fn trusted(ip: IpAddr) -> bool {
    match ip {
        IpAddr::V4(v4) => v4.is_loopback() || v4.is_private(),
        IpAddr::V6(v6) => v6.is_loopback(),
    }
}

impl Defense {
    pub fn new(file: Option<PathBuf>) -> Self {
        let mut state = State::default();
        if let Some(text) = file.as_ref().and_then(|f| std::fs::read_to_string(f).ok()) {
            state.bans = serde_json::from_str(&text).unwrap_or_default();
        }
        Defense { state: Mutex::new(state), file }
    }

    fn lock(&self) -> std::sync::MutexGuard<'_, State> {
        self.state.lock().unwrap_or_else(|poisoned| poisoned.into_inner())
    }

    fn ban(&self, state: &mut State, ip: IpAddr, reason: &str, now: u64) {
        let count = state.bans.get(&ip).map(|b| b.count).unwrap_or(0) + 1;
        let days = (1u64 << (count - 1).min(5)).min(30);
        state.bans.insert(ip, Ban { until: now + days * DAY, count, reason: reason.into() });
        crate::log!("adresse bloquée {} jour(s) : {reason}", days);
        if let Some(file) = &self.file {
            if let Ok(text) = serde_json::to_string(&state.bans) {
                let _ = std::fs::write(file, text);
            }
        }
    }

    /// Faux si la demande doit être refusée. `target` : chemin et paramètres, tels que reçus.
    pub fn allows(&self, ip: IpAddr, target: &str, now: u64) -> bool {
        if trusted(ip) {
            return true;
        }
        let mut state = self.lock();
        if state.bans.get(&ip).is_some_and(|b| b.until > now) {
            return false;
        }
        let lower = target.to_ascii_lowercase();
        let decoded = crate::util::percent_decode(&lower.replace('+', " "))
            .unwrap_or_else(|| lower.clone())
            .to_ascii_lowercase();
        let path = decoded.split('?').next().unwrap_or("");
        if TRAPS.iter().any(|t| path.starts_with(t)) || path.ends_with(".php") {
            self.ban(&mut state, ip, "page piège", now);
            return false;
        }
        if INJECTIONS.iter().any(|s| decoded.contains(s)) {
            self.ban(&mut state, ip, "tentative d'injection", now);
            return false;
        }
        true
    }

    /// Faux au-delà de la limite d'appels d'une minute.
    pub fn count_api(&self, ip: IpAddr, now: u64) -> bool {
        if trusted(ip) {
            return true;
        }
        let minute = now / 60;
        let mut state = self.lock();
        if state.hits.len() > 50_000 {
            state.hits.retain(|_, v| v.0 == minute);
        }
        let entry = state.hits.entry(ip).or_insert((minute, 0));
        if entry.0 != minute {
            *entry = (minute, 0);
        }
        entry.1 += 1;
        entry.1 <= API_PER_MINUTE
    }

    /// Plusieurs clés différentes refusées : quelqu'un les devine.
    pub fn bad_key(&self, ip: IpAddr, key: &str, now: u64) {
        if trusted(ip) {
            return;
        }
        let mut state = self.lock();
        if state.bad_keys.len() > 10_000 {
            state.bad_keys.retain(|_, v| now.saturating_sub(v.0) < BAD_KEY_WINDOW);
        }
        let entry = state.bad_keys.entry(ip).or_insert_with(|| (now, HashSet::new()));
        if now.saturating_sub(entry.0) >= BAD_KEY_WINDOW {
            *entry = (now, HashSet::new());
        }
        entry.1.insert(key.chars().take(80).collect());
        if entry.1.len() >= BAD_KEYS {
            state.bad_keys.remove(&ip);
            self.ban(&mut state, ip, "essais de clés", now);
        }
    }

    pub fn list(&self, now: u64) -> Vec<serde_json::Value> {
        self.lock()
            .bans
            .iter()
            .filter(|(_, b)| b.until > now)
            .map(|(ip, b)| {
                serde_json::json!({
                    "address": ip.to_string(), "until": crate::util::iso(b.until),
                    "count": b.count, "reason": b.reason,
                })
            })
            .collect()
    }

    pub fn clear(&self) {
        let mut state = self.lock();
        state.bans.clear();
        state.bad_keys.clear();
        if let Some(file) = &self.file {
            let _ = std::fs::write(file, "{}");
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn outside() -> IpAddr {
        "41.243.1.2".parse().unwrap()
    }

    #[test]
    fn traps_ban_and_local_addresses_never_do() {
        let defense = Defense::new(None);
        assert!(defense.allows(outside(), "/rest/v1/sermons?title=ilike.*reunion*", 100));
        assert!(!defense.allows(outside(), "/.env", 100));
        assert!(!defense.allows(outside(), "/rest/v1/sermons", 101));
        assert!(defense.allows(outside(), "/rest/v1/sermons", 100 + DAY + 1));
        assert!(defense.allows("127.0.0.1".parse().unwrap(), "/.env", 100));
    }

    #[test]
    fn injections_are_seen_through_encoding() {
        let defense = Defense::new(None);
        assert!(!defense.allows(outside(), "/rest/v1/sermons?id=eq.1%20UNION%20SELECT%201", 100));
    }

    #[test]
    fn five_different_keys_ban_the_same_one_does_not() {
        let defense = Defense::new(None);
        for _ in 0..20 {
            defense.bad_key(outside(), "ancienne", 100);
        }
        assert!(defense.allows(outside(), "/", 100));
        for key in ["a", "b", "c", "d"] {
            defense.bad_key(outside(), key, 100);
        }
        assert!(!defense.allows(outside(), "/", 100));
        defense.clear();
        assert!(defense.allows(outside(), "/", 100));
    }

    #[test]
    fn a_flood_is_slowed() {
        let defense = Defense::new(None);
        for _ in 0..API_PER_MINUTE {
            assert!(defense.count_api(outside(), 600));
        }
        assert!(!defense.count_api(outside(), 601));
        assert!(defense.count_api(outside(), 661));
    }
}
