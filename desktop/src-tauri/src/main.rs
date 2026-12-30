#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]
mod agent;
mod history;
mod secrets;
mod storage;
mod terminal;
mod tray;
mod workspace;

use std::{
    collections::HashSet,
    fs,
    path::PathBuf,
    sync::{LazyLock, Mutex},
};
use tauri::{AppHandle, Manager};
use tauri_plugin_dialog::DialogExt;

// Only grant directories selected in a native dialog. A restored webview state
// (or a path printed by the model) is not authority to start a process there.
static PROJECTS: LazyLock<Mutex<HashSet<PathBuf>>> = LazyLock::new(Default::default);
type Result<T> = std::result::Result<T, String>;
fn err(e: impl std::fmt::Display) -> String {
    e.to_string()
}
fn data(app: &AppHandle) -> Result<PathBuf> {
    let dir = app.path().app_data_dir().map_err(err)?;
    fs::create_dir_all(&dir).map_err(err)?;
    Ok(dir)
}
fn checked_root(root: &str) -> Result<PathBuf> {
    let path = dunce::canonicalize(root).map_err(err)?;
    if !path.is_dir() || !PROJECTS.lock().map_err(err)?.contains(&path) {
        return Err("请重新选择项目文件夹".into());
    }
    Ok(path)
}
fn session_dir(app: &AppHandle, id: &str) -> Result<PathBuf> {
    uuid::Uuid::parse_str(id).map_err(err)?;
    Ok(storage::root(app)?.join("workspaces").join(id))
}
#[tauri::command]
async fn choose_project(app: AppHandle) -> Result<Option<String>> {
    let Some(folder) = app.dialog().file().blocking_pick_folder() else {
        return Ok(None);
    };
    let path = dunce::canonicalize(folder.into_path().map_err(err)?).map_err(err)?;
    let mut paths = PROJECTS.lock().map_err(err)?;
    paths.insert(path.clone());
    fs::write(
        data(&app)?.join("projects.json"),
        serde_json::to_vec(&*paths).map_err(err)?,
    )
    .map_err(err)?;
    Ok(Some(path.to_string_lossy().into_owned()))
}
#[tauri::command]
fn read_settings(app: AppHandle) -> Result<serde_json::Value> {
    let file = data(&app)?.join("settings.json");
    if !file.exists() {
        return Ok(serde_json::json!({}));
    }
    let bytes = fs::read(file).map_err(err)?;
    let clear = secrets::open(&bytes)?;
    serde_json::from_slice(&clear).map_err(err)
}
#[tauri::command]
fn save_settings(app: AppHandle, settings: serde_json::Value) -> Result<()> {
    use std::io::Write;
    storage::validate(&app, settings["chatDirectory"].as_str().unwrap_or_default())?;
    let dir = data(&app)?;
    let mut options = fs::OpenOptions::new();
    options.create_new(true).write(true);
    #[cfg(unix)]
    {
        use std::os::unix::fs::OpenOptionsExt;
        options.mode(0o600);
    }
    let tmp = dir.join(format!("{}.tmp", uuid::Uuid::new_v4()));
    let mut f = options.open(&tmp).map_err(err)?;
    f.write_all(&secrets::seal(
        &serde_json::to_vec(&settings).map_err(err)?,
    )?)
    .map_err(err)?;
    f.sync_all().map_err(err)?;
    drop(f);
    fs::rename(tmp, dir.join("settings.json")).map_err(err)
}
#[tauri::command]
fn fork_session(app: AppHandle, source: String, id: String) -> Result<()> {
    use std::io::Write;
    uuid::Uuid::parse_str(&source).map_err(err)?;
    uuid::Uuid::parse_str(&id).map_err(err)?;
    let dir = storage::root(&app)?.join("sessions");
    let path = dir.join(format!("pi-{source}.jsonl"));
    if path.is_symlink() {
        return Err("Invalid session".into());
    }
    let text = fs::read_to_string(path).map_err(err)?;
    let (first, entries) = text.split_once('\n').ok_or("Missing session header")?;
    let mut header: serde_json::Value = serde_json::from_str(first).map_err(err)?;
    if header["type"] != "session" {
        return Err("Invalid session".into());
    }
    header["id"] = serde_json::Value::String(id.clone());
    let mut target = fs::File::create_new(dir.join(format!("pi-{id}.jsonl"))).map_err(err)?;
    write!(target, "{header}\n{entries}").map_err(err)
}
#[tauri::command]
fn recycle_session(app: AppHandle, id: String) -> Result<()> {
    uuid::Uuid::parse_str(&id).map_err(err)?;
    let path = storage::root(&app)?
        .join("sessions")
        .join(format!("pi-{id}.jsonl"));
    if path.exists() {
        trash::delete(path).map_err(err)?
    }
    Ok(())
}
fn main() {
    tauri::Builder::default()
        .plugin(tauri_plugin_dialog::init())
        .plugin(tauri_plugin_opener::init())
        .plugin(tauri_plugin_notification::init())
        .manage(agent::Agents::default())
        .manage(terminal::Terminals::default())
        .setup(|app| {
            let settings = read_settings(app.handle().clone())?;
            storage::init(
                app.handle(),
                settings["chatDirectory"].as_str().unwrap_or_default(),
            )?;
            let path = app.path().app_data_dir()?.join("projects.json");
            if path.exists() {
                *PROJECTS.lock().unwrap() = serde_json::from_slice(&fs::read(path)?)?;
            }
            if let Err(e) = tray::init(app.handle()) {
                eprintln!("Tray unavailable: {e}")
            }
            Ok(())
        })
        .on_window_event(tray::window_event)
        .invoke_handler(tauri::generate_handler![
            choose_project,
            read_settings,
            save_settings,
            recycle_session,
            fork_session,
            agent::agent_rpc,
            agent::agent_stop,
            agent::runtime_task,
            workspace::workspace,
            history::session_reference,
            history::session_identity,
            history::activity,
            storage::choose_storage,
            storage::open_sessions,
            tray::tray_menu,
            tray::quit,
            terminal::terminal_start,
            terminal::terminal_write,
            terminal::terminal_resize,
            terminal::terminal_stop
        ])
        .build(tauri::generate_context!())
        .expect("PiLite startup failed")
        .run(|app, event| {
            if matches!(event, tauri::RunEvent::Exit) {
                app.state::<terminal::Terminals>().stop_all();
                tauri::async_runtime::block_on(agent::shutdown(app));
            }
        });
}
