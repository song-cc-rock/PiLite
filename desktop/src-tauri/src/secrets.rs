//! The webview never stores provider credentials in its local storage. The OS
//! credential store holds one random key, not a potentially huge provider list.
use crate::{err, Result};
use aes_gcm::{
    aead::{Aead, AeadCore, OsRng},
    Aes256Gcm, KeyInit, Nonce,
};
use std::sync::Mutex;
const MAGIC: &[u8] = b"PiLite\x01";
static LOCK: Mutex<()> = Mutex::new(());
fn cipher(create: bool) -> Result<Aes256Gcm> {
    let _lock = LOCK.lock().map_err(err)?;
    let entry = keyring::Entry::new("com.songccrock.pilite.desktop", "settings-v1").map_err(err)?;
    let key = match entry.get_secret() {
        Ok(key) => key,
        Err(keyring::Error::NoEntry) if create => {
            let key = Aes256Gcm::generate_key(OsRng);
            entry.set_secret(&key).map_err(err)?;
            key.to_vec()
        }
        Err(e) => return Err(err(e)),
    };
    Aes256Gcm::new_from_slice(&key).map_err(err)
}
pub fn seal(clear: &[u8]) -> Result<Vec<u8>> {
    let nonce = Aes256Gcm::generate_nonce(&mut OsRng);
    let mut out = MAGIC.to_vec();
    out.extend_from_slice(&nonce);
    out.extend(cipher(true)?.encrypt(&nonce, clear).map_err(err)?);
    Ok(out)
}
pub fn open(bytes: &[u8]) -> Result<Vec<u8>> {
    let payload = bytes
        .strip_prefix(MAGIC)
        .filter(|b| b.len() >= 28)
        .ok_or("Invalid PiLite settings format")?;
    let (nonce, encrypted) = payload.split_at(12);
    cipher(false)?
        .decrypt(Nonce::from_slice(nonce), encrypted)
        .map_err(err)
}
