#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]
mod agent;
mod cache;
mod chat_events;
mod history;
#[cfg(target_os = "macos")]
mod mac_install;
#[cfg(target_os = "macos")]
mod mac_proxy;
#[cfg(target_os = "macos")]
mod mac_uninstall;
mod secrets;
mod storage;
mod terminal;
mod tray;
mod updates;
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
// Keep configuration separate from Tauri's chat registry and runtime caches.
#[cfg(windows)]
fn config_dir(app: &AppHandle) -> Result<PathBuf> {
    let local = app.path().local_data_dir().map_err(err)?.join("PiLite");
    storage::directory(local, true)
}
#[cfg(not(windows))]
fn config_dir(app: &AppHandle) -> Result<PathBuf> {
    data(app)
}
fn config_file(app: &AppHandle, name: &str) -> Result<PathBuf> {
    let dir = config_dir(app)?;
    let path = dir.join(name);
    // Preserve the original encrypted file for rollback. Never replace a local edit.
    if !path.try_exists().map_err(err)? {
        let legacy = data(app)?.join(name);
        if legacy != path && legacy.try_exists().map_err(err)? {
            replace_file(&dir, name, &fs::read(legacy).map_err(err)?)?;
        }
    }
    Ok(path)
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
    let dir = storage::directory(storage::root(app)?.join("workspaces"), true)?;
    storage::directory(dir.join(id), true)
}
#[tauri::command]
async fn choose_project(app: AppHandle) -> Result<Option<String>> {
    let Some(folder) = app.dialog().file().blocking_pick_folder() else {
        return Ok(None);
    };
    let path = dunce::canonicalize(folder.into_path().map_err(err)?).map_err(err)?;
    let mut paths = PROJECTS.lock().map_err(err)?;
    let mut updated = paths.clone();
    updated.insert(path.clone());
    save_projects(&app, &updated)?;
    *paths = updated;
    Ok(Some(path.to_string_lossy().into_owned()))
}
#[tauri::command]
fn read_settings(app: AppHandle) -> Result<serde_json::Value> {
    let file = config_file(&app, "settings.json")?;
    if !file.try_exists().map_err(err)? {
        return Ok(serde_json::json!({}));
    }
    let bytes = fs::read(file).map_err(err)?;
    let clear = secrets::open(&bytes)?;
    serde_json::from_slice(&clear).map_err(err)
}
// Let the webview report startup failures and retry without silently replacing
// corrupt configuration, unavailable credentials or a disconnected data disk.
#[tauri::command]
fn initialize(app: AppHandle) -> Result<serde_json::Value> {
    let mut settings = read_settings(app.clone())?;
    if !settings.is_object() {
        return Err("Invalid PiLite settings".into());
    }
    settings["configDirectory"] = serde_json::to_value(config_dir(&app)?).map_err(err)?;
    let path = config_file(&app, "projects.json")?;
    let projects = if path.try_exists().map_err(err)? {
        serde_json::from_slice(&fs::read(path).map_err(err)?).map_err(err)?
    } else {
        HashSet::new()
    };
    let default = storage::init(&app, settings["chatDirectory"].as_str().unwrap_or_default())?;
    settings["defaultChatDirectory"] = serde_json::to_value(default).map_err(err)?;
    *PROJECTS.lock().map_err(err)? = projects;
    settings["sessionDirectory"] =
        serde_json::to_value(storage::root(&app)?.join("sessions")).map_err(err)?;
    Ok(settings)
}
fn save_projects(app: &AppHandle, projects: &HashSet<PathBuf>) -> Result<()> {
    replace_file(
        &config_dir(app)?,
        "projects.json",
        &serde_json::to_vec(projects).map_err(err)?,
    )
}
#[tauri::command]
fn save_settings(app: AppHandle, settings: serde_json::Value) -> Result<()> {
    storage::validate(&app, settings["chatDirectory"].as_str().unwrap_or_default())?;
    let encrypted = secrets::seal(&serde_json::to_vec(&settings).map_err(err)?)?;
    replace_file(&config_dir(&app)?, "settings.json", &encrypted)
}
fn replace_file(dir: &std::path::Path, name: &str, bytes: &[u8]) -> Result<()> {
    use std::io::Write;
    let mut options = fs::OpenOptions::new();
    options.create_new(true).write(true);
    #[cfg(unix)]
    {
        use std::os::unix::fs::OpenOptionsExt;
        options.mode(0o600);
    }
    let tmp = dir.join(format!("{}.tmp", uuid::Uuid::new_v4()));
    let mut f = options.open(&tmp).map_err(err)?;
    let result = f.write_all(bytes).and_then(|_| f.sync_all());
    drop(f);
    let result = result.and_then(|_| fs::rename(&tmp, dir.join(name)));
    if result.is_err() {
        let _ = fs::remove_file(tmp);
    }
    result.map_err(err)
}
#[test]
fn configuration_writes_replace_and_clean_up_on_failure() {
    let dir = std::env::temp_dir().join(uuid::Uuid::new_v4().to_string());
    fs::create_dir(&dir).unwrap();
    replace_file(&dir, "projects.json", b"old").unwrap();
    replace_file(&dir, "projects.json", b"new").unwrap();
    fs::create_dir(dir.join("blocked")).unwrap();
    assert!(replace_file(&dir, "blocked", b"test").is_err());
    assert_eq!(fs::read(dir.join("projects.json")).unwrap(), b"new");
    assert_eq!(fs::read_dir(&dir).unwrap().count(), 2);
    fs::remove_dir_all(dir).unwrap();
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
fn recycle(path: &std::path::Path) -> Result<()> {
    #[cfg(target_os = "macos")]
    {
        // NSFileManager does not need permission to automate Finder.
        use trash::macos::{DeleteMethod, TrashContextExtMacos};
        let mut context = trash::TrashContext::new();
        context.set_delete_method(DeleteMethod::NsFileManager);
        context.delete(path).map_err(err)
    }
    #[cfg(not(target_os = "macos"))]
    trash::delete(path).map_err(err)
}
#[tauri::command]
fn recycle_session(app: AppHandle, id: String, expected_modified: Option<u64>) -> Result<()> {
    uuid::Uuid::parse_str(&id).map_err(err)?;
    if let Some(expected) = expected_modified {
        if storage::session_modified(app.clone(), id.clone())? != Some(expected) {
            return Err("会话文件已更改，请重试".into());
        }
    }
    let path = storage::root(&app)?
        .join("sessions")
        .join(format!("pi-{id}.jsonl"));
    if path.exists() {
        recycle(&path)?
    }
    Ok(())
}
fn main() {
    let app = tauri::Builder::default()
        .plugin(tauri_plugin_dialog::init())
        .plugin(tauri_plugin_opener::init())
        .plugin(tauri_plugin_notification::init())
        .manage(updates::Updates::default())
        .manage(agent::Agents::default())
        .manage(terminal::Terminals::default())
        .setup(|app| {
            #[cfg(target_os = "macos")]
            if let Some(window) = app.get_webview_window("main") {
                extern "C" {
                    fn pilite_size_window_buttons(window: *mut std::ffi::c_void);
                }
                // Setup runs on the main thread while the window is alive.
                unsafe { pilite_size_window_buttons(window.ns_window()?) };
            }
            if let Err(e) = tray::init(app.handle()) {
                eprintln!("Tray unavailable: {e}")
            }
            Ok(())
        })
        .on_window_event(tray::window_event)
        .invoke_handler(tauri::generate_handler![
            initialize,
            choose_project,
            read_settings,
            save_settings,
            recycle_session,
            fork_session,
            agent::bundled_model_name,
            agent::agent_rpc,
            agent::agent_stop,
            agent::runtime_task,
            agent::link_preview,
            cache::cache_info,
            workspace::workspace,
            history::session_reference,
            history::session_identity,
            history::activity,
            storage::choose_storage,
            storage::open_sessions,
            storage::session_modified,
            tray::tray_menu,
            tray::enable_exit_guard,
            tray::quit,
            updates::update_status,
            updates::update_click,
            terminal::terminal_start,
            terminal::terminal_write,
            terminal::terminal_resize,
            terminal::terminal_stop
        ])
        .build(tauri::generate_context!())
        .expect("PiLite startup failed");
    // Configured windows are created at RunEvent::Ready, not during build.
    let profile = cache::profile(app.handle());
    cache::cleanup_offline(profile.as_deref(), false);
    let code = app.run_return(|app, event| {
        if let tauri::RunEvent::ExitRequested {
            code: None,
            ref api,
            ..
        } = event
        {
            if tray::request_exit(app) {
                api.prevent_exit();
            }
        }
        if matches!(event, tauri::RunEvent::Exit) {
            app.state::<terminal::Terminals>().stop_all();
            tauri::async_runtime::block_on(agent::shutdown(app));
            cache::cleanup_tools();
            updates::on_exit(app);
        }
    });
    cache::cleanup_offline(profile.as_deref(), true);
    #[cfg(target_os = "macos")]
    mac_uninstall::finish();
    std::process::exit(code);
}
