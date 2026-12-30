use base64::{engine::general_purpose::STANDARD, Engine};
use portable_pty::{native_pty_system, ChildKiller, CommandBuilder, MasterPty, PtySize};
use std::{
    collections::HashMap,
    io::{Read, Write},
    sync::{Arc, Mutex},
    thread,
};
use tauri::{async_runtime::spawn_blocking, ipc::Channel, State};

struct Session {
    killer: Box<dyn ChildKiller + Send + Sync>,
    writer: Arc<Mutex<Box<dyn Write + Send>>>,
    master: Arc<Mutex<Box<dyn MasterPty + Send>>>,
}

type Sessions = Mutex<HashMap<String, Session>>;

#[derive(Default)]
pub struct Terminals(Arc<Sessions>);

impl Terminals {
    // Call on window teardown, including when JS cannot run its cleanup.
    pub fn stop_all(&self) {
        let sessions = std::mem::take(&mut *self.0.lock().unwrap());
        for mut session in sessions.into_values() {
            let _ = session.killer.kill();
        }
    }
}

impl Drop for Terminals {
    fn drop(&mut self) {
        self.stop_all();
    }
}

fn stop(sessions: &Sessions, id: &str) {
    let removed = sessions.lock().unwrap().remove(id);
    if let Some(mut session) = removed {
        let _ = session.killer.kill();
    }
}

#[cfg(windows)]
fn shell() -> CommandBuilder {
    use std::{env::var_os, path::PathBuf};
    let program = [
        ("ProgramFiles", r"PowerShell\7\pwsh.exe"),
        ("LOCALAPPDATA", r"Microsoft\WindowsApps\pwsh.exe"),
        (
            "SystemRoot",
            r"System32\WindowsPowerShell\v1.0\powershell.exe",
        ),
    ]
    .into_iter()
    .filter_map(|(key, suffix)| var_os(key).map(|dir| PathBuf::from(dir).join(suffix)))
    .find(|path| path.is_file())
    .unwrap_or_else(|| PathBuf::from(r"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"));
    let mut cmd = CommandBuilder::new(program);
    cmd.arg("-NoProfile");
    cmd
}

#[cfg(not(windows))]
fn shell() -> CommandBuilder {
    CommandBuilder::new(std::env::var_os("SHELL").unwrap_or_else(|| "/bin/sh".into()))
}

fn size(cols: u16, rows: u16) -> PtySize {
    PtySize {
        cols: cols.clamp(2, 4096),
        rows: rows.clamp(1, 4096),
        ..Default::default()
    }
}

fn error(err: impl std::fmt::Display) -> String {
    err.to_string()
}

#[tauri::command]
pub async fn terminal_start(
    state: State<'_, Terminals>,
    root: String,
    cols: u16,
    rows: u16,
    output: Channel<Option<String>>,
) -> Result<String, String> {
    let sessions = state.0.clone();
    spawn_blocking(move || {
        let mut cmd = shell();
        cmd.cwd(crate::checked_root(&root)?);
        cmd.env("TERM", "xterm-256color");
        cmd.env("COLORTERM", "truecolor");
        let pair = native_pty_system()
            .openpty(size(cols, rows))
            .map_err(error)?;
        let mut reader = pair.master.try_clone_reader().map_err(error)?;
        let writer = pair.master.take_writer().map_err(error)?;
        let mut child = pair.slave.spawn_command(cmd).map_err(error)?;
        drop(pair.slave);
        let id = uuid::Uuid::new_v4().to_string();
        let session = Session {
            killer: child.clone_killer(),
            writer: Arc::new(Mutex::new(writer)),
            master: Arc::new(Mutex::new(pair.master)),
        };
        sessions.lock().unwrap().insert(id.clone(), session);

        // ConPTY can keep stdout open until the master is dropped. Reap the
        // child independently and never close the master under the map lock.
        let registry = Arc::downgrade(&sessions);
        let key = id.clone();
        thread::spawn(move || {
            let _ = child.wait();
            if let Some(map) = registry.upgrade() {
                let session = map.lock().unwrap().remove(&key);
                drop(session);
            }
        });
        let key = id.clone();
        let registry = Arc::downgrade(&sessions);
        thread::spawn(move || {
            // Preserve incomplete UTF-8 across reads; xterm decodes the byte stream.
            let mut buf = [0; 16384];
            loop {
                match reader.read(&mut buf) {
                    Ok(0) => break,
                    Ok(n) => {
                        if output.send(Some(STANDARD.encode(&buf[..n]))).is_err() {
                            if let Some(map) = registry.upgrade() {
                                thread::spawn(move || stop(&map, &key));
                            }
                            let _ = std::io::copy(&mut reader, &mut std::io::sink());
                            return;
                        }
                    }
                    Err(e) if e.kind() == std::io::ErrorKind::Interrupted => continue,
                    Err(_) => break,
                }
            }
            let _ = output.send(None);
        });
        Ok(id)
    })
    .await
    .map_err(error)?
}

#[tauri::command]
pub async fn terminal_write(
    state: State<'_, Terminals>,
    id: String,
    data: String,
) -> Result<(), String> {
    let writer = state.0.lock().unwrap().get(&id).map(|s| s.writer.clone());
    if let Some(writer) = writer {
        spawn_blocking(move || writer.lock().unwrap().write_all(data.as_bytes()))
            .await
            .map_err(error)?
            .map_err(error)?;
    }
    Ok(())
}

#[tauri::command]
pub async fn terminal_resize(
    state: State<'_, Terminals>,
    id: String,
    cols: u16,
    rows: u16,
) -> Result<(), String> {
    let master = state.0.lock().unwrap().get(&id).map(|s| s.master.clone());
    if let Some(master) = master {
        spawn_blocking(move || master.lock().unwrap().resize(size(cols, rows)))
            .await
            .map_err(error)?
            .map_err(error)?;
    }
    Ok(())
}

#[tauri::command]
pub async fn terminal_stop(state: State<'_, Terminals>, id: String) -> Result<(), String> {
    let sessions = state.0.clone();
    spawn_blocking(move || stop(&sessions, &id))
        .await
        .map_err(error)
}
