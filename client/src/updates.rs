use crate::{agent, err, Result};
use serde::Serialize;
use sha2::{Digest, Sha256};
use std::{
    fs::{self, File},
    io::Read,
    path::{Path, PathBuf},
    sync::Mutex,
    time::{Duration, SystemTime},
};
#[cfg(not(target_os = "macos"))]
use std::process::Command;
use tauri::{AppHandle, Emitter, Manager};
use tokio::{io::{AsyncBufReadExt, BufReader}, sync::mpsc, time::timeout};

#[derive(Clone, Default, Serialize)]
pub struct Status {
    version: Option<String>,
    phase: &'static str,
    progress: Option<u64>,
    error: Option<String>,
}

struct Pending {
    installer: PathBuf,
    // Deny writes/deletion between verification and CreateProcess on Windows.
    _verified: File,
    directory: PathBuf,
}

#[derive(Default)]
struct State {
    status: Status,
    input: Option<mpsc::UnboundedSender<bool>>,
    #[cfg(not(target_os = "macos"))]
    pending: Option<Pending>,
    #[cfg(target_os = "macos")]
    pending: Option<crate::mac_install::Prepared>,
    restart: bool,
    staging: Option<tempfile::TempDir>,
}

#[derive(Default)]
pub struct Updates(Mutex<State>);

fn publish(app: &AppHandle, status: &Status) {
    app.state::<Updates>().0.lock().unwrap().status = status.clone();
    let _ = app.emit("update-status", status);
}

// The native clock continues to run while the tray's webview is suspended.
// On activation, also compare wall time in case the machine was asleep.
#[tauri::command]
pub fn update_status(app: AppHandle) -> Status {
    let updates = app.state::<Updates>();
    let mut state = updates.0.lock().unwrap();
    if let Some(tx) = &state.input {
        let _ = tx.send(false);
    } else {
        let (tx, rx) = mpsc::unbounded_channel();
        state.input = Some(tx);
        tauri::async_runtime::spawn(worker(app.clone(), rx));
    }
    state.status.clone()
}

#[tauri::command]
pub fn update_click(app: AppHandle) {
    let updates = app.state::<Updates>();
    let state = updates.0.lock().unwrap();
    if let Some(tx) = &state.input {
        if matches!(state.status.phase, "available" | "paused" | "failed" | "downloading") {
            let _ = tx.send(true);
        }
    }
}

#[cfg(windows)]
fn install_directory() -> Result<PathBuf> {
    use winreg::{enums::HKEY_CURRENT_USER, RegKey};
    let dir: String = RegKey::predef(HKEY_CURRENT_USER)
        .open_subkey(r"Software\Microsoft\Windows\CurrentVersion\Uninstall\PiLite")
        .and_then(|key| key.get_value("InstallLocation"))
        .map_err(|_| "install")?;
    let dir = PathBuf::from(dir.trim_matches('"'));
    let exe = std::env::current_exe().map_err(err)?;
    if !dir.is_absolute() || !dir.join("uninstall.exe").is_file()
        || dunce::canonicalize(dir.join("pilite.exe")).map_err(|_| "install")?
            != dunce::canonicalize(exe).map_err(err)?
    {
        return Err("install".into());
    }
    Ok(dir)
}

#[cfg(not(any(windows, target_os = "macos")))]
fn install_directory() -> Result<PathBuf> {
    Ok(PathBuf::new())
}

fn verify(dir: &Path, digest: String, directory: PathBuf) -> Result<Pending> {
    let installer = dir.join(if cfg!(windows) { "PiLite-setup.exe" } else { "PiLite.dmg" });
    fs::rename(dir.join("download.part"), &installer).map_err(err)?;
    let mut options = File::options();
    options.read(true);
    #[cfg(windows)]
    {
        use std::os::windows::fs::OpenOptionsExt;
        options.share_mode(1); // FILE_SHARE_READ
    }
    let mut file = options.open(&installer).map_err(err)?;
    let mut hash = Sha256::new();
    let mut buf = vec![0; 128 * 1024];
    loop {
        let n = file.read(&mut buf).map_err(err)?;
        if n == 0 { break; }
        hash.update(&buf[..n]);
    }
    let actual: String = hash.finalize().iter().map(|b| format!("{b:02x}")).collect();
    if actual != digest {
        drop(file);
        let _ = fs::remove_file(installer);
        return Err("checksum".into());
    }
    Ok(Pending { installer, _verified: file, directory })
}

async fn run(app: &AppHandle, status: &mut Status, download: bool, rx: &mut mpsc::UnboundedReceiver<bool>) -> Result<()> {
    let mut cmd = agent::release_command(app)?;
    let mut dir = PathBuf::new();
    let mut directory = PathBuf::new();
    if download {
        #[cfg(target_os = "macos")]
        { directory = crate::mac_install::location(app)?; }
        #[cfg(not(target_os = "macos"))]
        { directory = install_directory()?; }
        let updates = app.state::<Updates>();
        let mut state = updates.0.lock().unwrap();
        if state.staging.is_none() {
            state.staging = Some(tempfile::Builder::new().prefix("PiLite-update-").tempdir().map_err(err)?);
        }
        dir = state.staging.as_ref().unwrap().path().to_owned();
        cmd.arg(&dir);
    }
    let mut child = cmd.spawn().map_err(err)?;
    let mut lines = BufReader::new(child.stdout.take().unwrap()).lines();
    let mut digest = None;
    let mut checked = false;
    let deadline = tokio::time::Instant::now() + Duration::from_secs(if download { 650 } else { 25 });
    loop {
        tokio::select! {
            _ = tokio::time::sleep_until(deadline) => return Err("timeout".into()),
            Some(click) = rx.recv() => {
                if click && status.phase == "downloading" {
                    child.kill().await.map_err(err)?;
                    status.phase = "paused";
                    return Ok(());
                }
                if click && !download {
                    child.kill().await.map_err(err)?;
                    return Err("clicked".into());
                }
            }
            line = lines.next_line() => {
                let Some(line) = line.map_err(err)? else { break };
                let msg: serde_json::Value = serde_json::from_str(&line).map_err(err)?;
                if let Some(error) = msg["error"].as_str() { return Err(error.to_owned()); }
                if let Some(value) = msg.get("version") {
                    checked = true;
                    let version = value.as_str().map(String::from);
                    if version != status.version {
                        *status = Status { version, phase: if download { "checking" } else { "available" }, ..Default::default() };
                        publish(app, status);
                    }
                }
                if msg["downloading"] == true || msg.get("progress").is_some() {
                    status.phase = "downloading";
                    if let Some(n) = msg.get("progress") { status.progress = n.as_u64(); }
                    publish(app, status);
                }
                if let Some(value) = msg["digest"].as_str() { digest = Some(value.to_owned()); }
            }
        }
    }
    if !timeout(Duration::from_secs(5), child.wait()).await.map_err(err)?.map_err(err)?.success() || !checked {
        return Err("network".into());
    }
    if download && status.version.is_some() {
        let digest = digest.ok_or("manifest")?;
        status.phase = "verifying";
        publish(app, status);
        #[cfg(target_os = "macos")]
        let version = status.version.clone().ok_or("manifest")?;
        let pending = tauri::async_runtime::spawn_blocking(move || {
            let package = verify(&dir, digest, directory)?;
            #[cfg(target_os = "macos")]
            return crate::mac_install::Prepared::prepare(package.directory, &package.installer, version)
                .map_err(|e| {
                    eprintln!("PiLite update preparation failed: {e}");
                    if e == "mac-location" { e } else { "mac-bundle".into() }
                });
            #[cfg(not(target_os = "macos"))]
            Ok::<_, String>(package)
        }).await.map_err(err)??;
        let updates = app.state::<Updates>();
        let mut state = updates.0.lock().unwrap();
        state.pending = Some(pending);
        #[cfg(target_os = "macos")]
        state.staging.take();
        status.phase = "ready";
    }
    Ok(())
}

async fn worker(app: AppHandle, mut rx: mpsc::UnboundedReceiver<bool>) {
    let mut status = Status::default();
    let mut due = SystemTime::now() + Duration::from_secs(15);
    loop {
        let delay = due.duration_since(SystemTime::now()).unwrap_or_default();
        let download = match timeout(delay, rx.recv()).await {
            Ok(Some(true)) => true,
            Ok(Some(false)) if SystemTime::now() < due => continue,
            Ok(None) => return,
            _ => false,
        };
        if download {
            status.phase = "checking";
            status.error = None;
            publish(&app, &status);
        }
        let result = run(&app, &mut status, download, &mut rx).await;
        due = SystemTime::now() + Duration::from_secs(if result.is_ok() { 14400 } else { 1800 });
        if let Err(error) = result {
            if error == "clicked" {
                let _ = app.state::<Updates>().0.lock().unwrap().input.as_ref().unwrap().send(true);
                continue;
            }
            if !download {
                // Offline: keep the last successful result without interrupting the user.
                eprintln!("PiLite release check failed: {error}");
                continue;
            }
            status.phase = if status.progress.is_some() && status.phase != "verifying" { "paused" } else { "failed" };
            status.error = Some(error);
        }
        publish(&app, &status);
        if status.phase == "ready" { return; }
    }
}

pub fn restart(app: &AppHandle, restart: bool) {
    app.state::<Updates>().0.lock().unwrap().restart = restart;
}

pub fn on_exit(app: &AppHandle) {
    let updates = app.state::<Updates>();
    let mut state = updates.0.lock().unwrap();
    #[cfg(target_os = "macos")]
    if crate::mac_uninstall::pending() {
        // A deferred update must never reinstall an app the user just removed.
        state.pending.take();
        state.staging.take();
        return;
    }
    let Some(pending) = state.pending.take() else {
        // Tauri may terminate the process without dropping its managed state.
        state.staging.take();
        return;
    };
    #[cfg(target_os = "macos")]
    {
        let restart = state.restart;
        drop(state);
        if let Err(error) = pending.install(restart) {
            crate::mac_install::show_error(&error);
        }
    }
    #[cfg(windows)]
    let result = {
        let mut cmd = Command::new(&pending.installer);
        cmd.args(["/S", "/UPDATE"]);
        if state.restart { cmd.arg("/R"); }
        // NSIS requires the unquoted install path as the final argument.
        use std::os::windows::process::CommandExt;
        cmd.raw_arg(format!("/D={}", pending.directory.display())).spawn()
    };
    #[cfg(not(any(windows, target_os = "macos")))]
    let result = Command::new("open").arg(&pending.installer).spawn();
    #[cfg(not(target_os = "macos"))]
    match result {
        Ok(_) => {
            if let Some(dir) = state.staging.take() { let _ = dir.keep(); }
        }
        Err(e) => {
            use tauri_plugin_dialog::DialogExt;
            app.dialog().message(e.to_string()).title("PiLite · 更新失败").blocking_show();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_a_verified_package_can_be_queued() {
        let stage = tempfile::tempdir().unwrap();
        let dir = stage.path();
        fs::write(dir.join("download.part"), b"abc").unwrap();
        assert!(matches!(verify(dir, "0".repeat(64), PathBuf::new()), Err(e) if e == "checksum"));
        assert_eq!(fs::read_dir(dir).unwrap().count(), 0);
        fs::write(dir.join("download.part"), b"abc").unwrap();
        let expected = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        let pending = verify(dir, expected.into(), PathBuf::new()).unwrap();
        assert_eq!(fs::read(&pending.installer).unwrap(), b"abc");
        #[cfg(windows)]
        assert!(fs::write(&pending.installer, b"replacement").is_err());
    }
}
