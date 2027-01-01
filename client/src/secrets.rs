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
fn entry() -> Result<keyring::Entry> {
    keyring::Entry::new("com.songccrock.pilite.desktop", "settings-v1").map_err(err)
}
#[cfg(target_os = "macos")]
pub fn forget() -> Result<()> {
    let _lock = LOCK.lock().map_err(err)?;
    match entry()?.delete_credential() {
        Ok(()) | Err(keyring::Error::NoEntry) => Ok(()),
        Err(e) => Err(err(e)),
    }
}
fn cipher(create: bool) -> Result<Aes256Gcm> {
    let _lock = LOCK.lock().map_err(err)?;
    let entry = entry()?;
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
// Provision only a fresh disposable Windows CI profile. Never built into the app.
#[cfg(all(windows, test))]
#[test]
#[ignore = "requires a fresh GitHub-hosted Windows runner"]
fn provision_mock_provider() {
    use std::{env, fs, io::Write, path::PathBuf};
    assert_eq!(
        env::var("RUNNER_ENVIRONMENT").as_deref(),
        Ok("github-hosted")
    );
    assert_eq!(env::var("GITHUB_ACTIONS").as_deref(), Ok("true"));
    let port: u16 = env::var("PILITE_QA_PORT").unwrap().parse().unwrap();
    let settings = serde_json::json!({
        "providers": [{"id":"qa-provider", "name":"QA", "api":"openai-completions",
            "endpoint": format!("http://127.0.0.1:{port}/v1"), "models":["mock"], "apiKey":"mock"}],
        "defaultModel":"qa-provider/mock", "systemProxy":false
    });
    let dir = PathBuf::from(env::var_os("APPDATA").unwrap()).join("com.songccrock.pilite.desktop");
    fs::create_dir_all(&dir).unwrap();
    let mut file = fs::File::create_new(dir.join("settings.json")).unwrap();
    file.write_all(&seal(&serde_json::to_vec(&settings).unwrap()).unwrap())
        .unwrap();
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
