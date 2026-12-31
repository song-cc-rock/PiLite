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

#[derive(Default)]
struct Registry {
    closed: bool,
    active: HashMap<String, Session>,
}
type Sessions = Mutex<Registry>;

#[derive(Default)]
pub struct Terminals(Arc<Sessions>);

impl Terminals {
    // Call on window teardown, including when JS cannot run its cleanup.
    pub fn stop_all(&self) {
        let sessions = {
            let mut registry = self.0.lock().unwrap();
            registry.closed = true;
            std::mem::take(&mut registry.active)
        };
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
    let removed = sessions.lock().unwrap().active.remove(id);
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
        start(
            sessions,
            shell(),
            crate::checked_root(&root)?,
            size(cols, rows),
            output,
        )
    })
    .await
    .map_err(error)?
}

fn start(
    sessions: Arc<Sessions>,
    mut cmd: CommandBuilder,
    root: std::path::PathBuf,
    dimensions: PtySize,
    output: Channel<Option<String>>,
) -> Result<String, String> {
    if sessions.lock().unwrap().closed {
        return Err("终端已关闭".into());
    }
    // portable-pty otherwise falls back to USERPROFILE if the directory disappeared.
    if !root.is_dir() {
        return Err("终端工作目录不可用".into());
    }
    cmd.cwd(root);
    cmd.env("TERM", "xterm-256color");
    cmd.env("COLORTERM", "truecolor");
    let pair = native_pty_system().openpty(dimensions).map_err(error)?;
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
    // Exit can race a pending spawn_blocking. Even a rejected child needs
    // its reader and waiter so closing ConPTY cannot block on full pipes.
    let closed = {
        let mut registry = sessions.lock().unwrap();
        registry.active.insert(id.clone(), session);
        registry.closed
    };

    // ConPTY can keep stdout open until the master is dropped. Reap the
    // child independently and never close the master under the map lock.
    let registry = Arc::downgrade(&sessions);
    let key = id.clone();
    thread::spawn(move || {
        let _ = child.wait();
        if let Some(map) = registry.upgrade() {
            let session = map.lock().unwrap().active.remove(&key);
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
    if closed {
        stop(&sessions, &id);
        return Err("终端已关闭".into());
    }
    Ok(id)
}

#[tauri::command]
pub async fn terminal_write(
    state: State<'_, Terminals>,
    id: String,
    data: String,
) -> Result<(), String> {
    let writer = state
        .0
        .lock()
        .unwrap()
        .active
        .get(&id)
        .map(|s| s.writer.clone());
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
    let master = state
        .0
        .lock()
        .unwrap()
        .active
        .get(&id)
        .map(|s| s.master.clone());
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

#[cfg(all(test, unix))]
#[test]
fn unix_pty_interaction() {
    use std::{sync::mpsc, time::Duration};
    let terms = Terminals::default();
    let (tx, rx) = mpsc::channel();
    let output = Channel::new(move |msg| {
        let _ = tx.send(msg.deserialize::<Option<String>>()?);
        Ok(())
    });
    let root = std::env::temp_dir().canonicalize().unwrap();
    let mut cmd = CommandBuilder::new("/bin/sh");
    cmd.args([
        "-c",
        "read value; printf 'output=%s\\n' \"$value\"; pwd; stty size",
    ]);
    let id = start(terms.0.clone(), cmd, root.clone(), size(101, 32), output).unwrap();
    let writer = terms.0.lock().unwrap().active[&id].writer.clone();
    writer
        .lock()
        .unwrap()
        .write_all("中文\n".as_bytes())
        .unwrap();
    drop(writer);
    let mut bytes = Vec::new();
    while let Some(data) = rx.recv_timeout(Duration::from_secs(10)).unwrap() {
        bytes.extend(STANDARD.decode(data).unwrap());
    }
    let text = String::from_utf8_lossy(&bytes);
    for expected in ["output=中文", root.to_str().unwrap(), "32 101"] {
        assert!(text.contains(expected), "{text:?}");
    }
}

#[cfg(all(test, windows))]
mod tests {
    use super::*;
    use std::{
        fs,
        path::Path,
        sync::mpsc,
        time::{Duration, Instant},
    };

    struct Tab<'a> {
        terms: &'a Terminals,
        id: String,
        rx: mpsc::Receiver<Option<String>>,
        probe: std::path::PathBuf,
    }
    impl<'a> Tab<'a> {
        fn open(terms: &'a Terminals, root: &Path) -> Result<Self, String> {
            let (tx, rx) = mpsc::channel();
            let output = Channel::new(move |msg| {
                let _ = tx.send(msg.deserialize::<Option<String>>()?);
                Ok(())
            });
            let mut cmd = shell();
            // Don't read or write the user's interactive history.
            let probe = root.join(uuid::Uuid::new_v4().to_string());
            cmd.env("PILITE_TEST_PROBE", &probe);
            // File.Create holds an exclusive Windows handle until the shell exits.
            cmd.args([
                "-NoExit",
                "-Command",
                concat!(
                    "Remove-Module PSReadLine -ErrorAction SilentlyContinue; ",
                    "$global:probe=[IO.File]::Create($env:PILITE_TEST_PROBE); ",
                    "function prompt { 'READY>' }"
                ),
            ]);
            for key in [
                "APPDATA",
                "LOCALAPPDATA",
                "USERPROFILE",
                "HOME",
                "TEMP",
                "TMP",
            ] {
                cmd.env(key, root.parent().unwrap());
            }
            let id = start(terms.0.clone(), cmd, root.into(), size(140, 30), output)?;
            Ok(Self {
                terms,
                id,
                rx,
                probe,
            })
        }
        fn ready(&self) {
            self.until(Some("READY>"));
            assert!(self.probe.is_file() && fs::File::open(&self.probe).is_err());
        }
        fn exited(&self) {
            self.until(None);
            let deadline = Instant::now() + Duration::from_secs(5);
            while fs::File::open(&self.probe).is_err() {
                assert!(
                    Instant::now() < deadline,
                    "shell still holds exclusive handle"
                );
                thread::sleep(Duration::from_millis(20));
            }
        }
        fn send(&self, text: &str) {
            let writer = self.terms.0.lock().unwrap().active[&self.id].writer.clone();
            writer.lock().unwrap().write_all(text.as_bytes()).unwrap();
        }
        fn until(&self, marker: Option<&str>) -> String {
            let deadline = Instant::now() + Duration::from_secs(15);
            let mut bytes = Vec::new();
            loop {
                match self
                    .rx
                    .recv_timeout(deadline.saturating_duration_since(Instant::now()))
                {
                    Ok(Some(data)) => {
                        bytes.extend(STANDARD.decode(data).unwrap());
                        if bytes.windows(4).any(|s| s == b"\x1b[6n") {
                            self.send("\x1b[1;1R");
                            bytes.clear();
                        }
                        if marker.is_some_and(|m| String::from_utf8_lossy(&bytes).contains(m)) {
                            break;
                        }
                    }
                    Ok(None) if marker.is_none() => break,
                    other => panic!(
                        "{other:?} waiting for {marker:?}: {:?}",
                        String::from_utf8_lossy(&bytes)
                    ),
                }
            }
            String::from_utf8_lossy(&bytes).into_owned()
        }
    }

    struct Temp(std::path::PathBuf);
    impl Drop for Temp {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn powershell_interaction_and_cleanup() {
        // Cargo's Windows test process can inherit CTRL_C_EVENT ignored.
        // Restore normal delivery before spawning the interactive shells.
        // SAFETY: NULL/FALSE resets the ignore bit, installing no callback.
        extern "system" {
            fn SetConsoleCtrlHandler(handler: usize, add: i32) -> i32;
        }
        unsafe {
            SetConsoleCtrlHandler(0, 0);
        }
        let base = std::env::temp_dir().join(uuid::Uuid::new_v4().to_string());
        fs::create_dir(&base).unwrap();
        let temp = Temp(base);
        let dir = temp.0.join("终端 project");
        fs::create_dir(&dir).unwrap();
        let terms = Terminals::default();
        assert!(Tab::open(&terms, &dir.join("missing")).is_err());
        assert!(start(
            terms.0.clone(),
            CommandBuilder::new(dir.join("missing.exe")),
            dir.clone(),
            size(80, 24),
            Channel::new(|_| Ok(()))
        )
        .is_err());
        assert!(terms.0.lock().unwrap().active.is_empty());
        let a = Tab::open(&terms, &dir).unwrap();
        let b = Tab::open(&terms, &dir).unwrap();
        a.ready();
        b.ready();
        let master = terms.0.lock().unwrap().active[&a.id].master.clone();
        master.lock().unwrap().resize(size(135, 35)).unwrap();
        drop(master);
        a.send("\"中文$([Console]::WindowWidth)x$([Console]::WindowHeight) $($pwd.Path)\"\r");
        let text = a.until(Some("终端 project"));
        assert!(
            text.contains("中文135x35") && text.contains('\x1b'),
            "{text:?}"
        );
        a.send("1..60 | % { 'row:' + $_ }; Start-Sleep 60\r");
        a.until(Some("row:60"));
        thread::sleep(Duration::from_millis(300));
        a.send("\x03");
        a.until(Some("READY>"));
        a.send("'resumed:' + (6 * 7)\r");
        a.until(Some("resumed:42"));
        a.send("exit\r");
        a.exited();
        assert!(!terms.0.lock().unwrap().active.contains_key(&a.id));
        let c = Tab::open(&terms, &dir).unwrap();
        c.ready();
        stop(&terms.0, &b.id);
        b.exited();
        terms.stop_all();
        c.exited();
        assert!(terms.0.lock().unwrap().active.is_empty());
        assert!(Tab::open(&terms, &dir).is_err());
    }
}
