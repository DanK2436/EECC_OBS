//! Chiffrement des copies : AES-256-GCM, clé tirée d'une phrase par scrypt.

use aes_gcm::aead::{Aead, KeyInit};
use aes_gcm::{Aes256Gcm, Nonce};
use std::path::Path;

const MAGIC: &[u8] = b"EECC1";

fn key(passphrase: &str, salt: &[u8]) -> Result<Aes256Gcm, String> {
    let params = scrypt::Params::new(15, 8, 1, 32).map_err(|e| e.to_string())?;
    let mut key = [0u8; 32];
    scrypt::scrypt(passphrase.as_bytes(), salt, &params, &mut key).map_err(|e| e.to_string())?;
    Aes256Gcm::new_from_slice(&key).map_err(|e| e.to_string())
}

pub fn seal(data: &[u8], passphrase: &str) -> Result<Vec<u8>, String> {
    let mut random = [0u8; 28];
    getrandom::getrandom(&mut random).map_err(|e| e.to_string())?;
    let (salt, nonce) = random.split_at(16);
    let sealed = key(passphrase, salt)?
        .encrypt(Nonce::from_slice(nonce), data)
        .map_err(|_| "chiffrement impossible".to_string())?;
    Ok([MAGIC, &random, &sealed].concat())
}

pub fn open(data: &[u8], passphrase: &str) -> Result<Vec<u8>, String> {
    let body = data.strip_prefix(MAGIC).filter(|b| b.len() > 28).ok_or("ce n'est pas une copie EECC")?;
    let (salt, rest) = body.split_at(16);
    let (nonce, sealed) = rest.split_at(12);
    key(passphrase, salt)?
        .decrypt(Nonce::from_slice(nonce), sealed)
        .map_err(|_| "phrase incorrecte, ou copie abîmée".to_string())
}

/// `eecc-gateway seal|open source cible`, la phrase venant de EECC_PASSPHRASE.
pub fn command(action: &str, source: &Path, target: &Path) -> Result<(), String> {
    let passphrase = std::env::var("EECC_PASSPHRASE").unwrap_or_default();
    if passphrase.len() < 12 {
        return Err("EECC_PASSPHRASE doit contenir au moins 12 caractères".into());
    }
    let data = std::fs::read(source).map_err(|e| e.to_string())?;
    let out = if action == "seal" { seal(&data, &passphrase)? } else { open(&data, &passphrase)? };
    std::fs::write(target, out).map_err(|e| e.to_string())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_copy_opens_only_with_its_phrase() {
        let sealed = seal(b"la base", "une phrase assez longue").unwrap();
        assert_eq!(open(&sealed, "une phrase assez longue").unwrap(), b"la base");
        assert!(open(&sealed, "une autre phrase longue").is_err());
        let mut damaged = sealed.clone();
        *damaged.last_mut().unwrap() ^= 1;
        assert!(open(&damaged, "une phrase assez longue").is_err());
    }
}
