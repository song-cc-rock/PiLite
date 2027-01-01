use crate::{err, Result};
use std::sync::atomic::{AtomicBool, Ordering};
use tauri::{
    menu::{Menu, MenuItem, PredefinedMenuItem},
    tray::{MouseButton, MouseButtonState, TrayIconBuilder, TrayIconEvent},
    AppHandle, Emitter, Manager,
};
static READY: AtomicBool = AtomicBool::new(false);
static EXIT: AtomicBool = AtomicBool::new(false);
static GUARD: AtomicBool = AtomicBool::new(false);
#[tauri::command]
pub fn enable_exit_guard() {
    GUARD.store(true, Ordering::SeqCst);
}
pub fn request_exit(app: &AppHandle) -> bool {
    if EXIT.load(Ordering::SeqCst) || !GUARD.load(Ordering::SeqCst) {
        return false;
    }
    show(app);
    app.emit("tray-action", "exit").is_ok()
}
fn show(app: &AppHandle) {
    if let Some(window) = app.get_webview_window("main") {
        let _ = window.show();
        let _ = window.unminimize();
        let _ = window.set_focus();
    }
}
#[derive(serde::Deserialize, serde::Serialize)]
pub struct Recent {
    id: String,
    title: String,
}
// Native menus size every row to the longest label. Budget twice as much
// space for CJK characters and reserve the ellipsis for truncated titles.
fn menu_title(title: &str) -> String {
    let mut text = String::new();
    let mut width = 0;
    for c in title.trim().chars().filter(|c| !c.is_control()) {
        width += if c.is_ascii() { 1 } else { 2 };
        if width > 34 {
            text.push('…');
            break;
        }
        text.push(c);
    }
    text
}
#[test]
fn compact_tray_titles() {
    assert_eq!(menu_title(" A&B\t "), "A&B");
    assert_eq!(menu_title(&"长".repeat(20)), "长".repeat(17) + "…");
    assert_eq!(menu_title(&"x".repeat(34)), "x".repeat(34));
}
#[tauri::command]
pub fn tray_menu(app: AppHandle, labels: [String; 5], recent: Vec<Recent>) -> Result<()> {
    let recent: Vec<_> = recent
        .into_iter()
        .filter(|row| uuid::Uuid::parse_str(&row.id).is_ok())
        .take(12)
        .map(|mut row| {
            row.title = menu_title(&row.title);
            row
        })
        .collect();
    #[cfg(target_os = "macos")]
    dock::update(&app, &labels, &recent)?;
    let icon = app.tray_by_id("main").ok_or("Tray unavailable")?;
    let menu = Menu::new(&app).map_err(err)?;
    let add = |id: &str, text: &str| -> Result<()> {
        let item = MenuItem::with_id(&app, id, text, true, None::<&str>).map_err(err)?;
        menu.append(&item).map_err(err)
    };
    add("show", &labels[0])?;
    add("new", &labels[1])?;
    if !recent.is_empty() {
        menu.append(&PredefinedMenuItem::separator(&app).map_err(err)?)
            .map_err(err)?;
    }
    for row in recent {
        add(&row.id, &row.title.replace('&', "&&"))?;
    }
    menu.append(&PredefinedMenuItem::separator(&app).map_err(err)?)
        .map_err(err)?;
    add("exit", &labels[2])?;
    icon.set_menu(Some(menu)).map_err(err)?;
    READY.store(true, Ordering::SeqCst);
    Ok(())
}
#[tauri::command]
pub fn quit(app: AppHandle, restart_update: Option<bool>, uninstall: Option<String>) -> Result<()> {
    #[cfg(target_os = "macos")]
    if let Some(language) = uninstall {
        if !crate::mac_uninstall::request(&app, &language)? {
            return Ok(());
        }
    }
    #[cfg(not(target_os = "macos"))]
    let _ = uninstall;
    crate::updates::restart(&app, restart_update.unwrap_or(false));
    EXIT.store(true, Ordering::SeqCst);
    // app.exit alone only hides the window. Destroy the last window first so
    // WebView2 can flush Local Storage and release the profile lock before Exit.
    #[cfg(windows)]
    if app.webview_windows().len() == 1
        && app
            .get_webview_window("main")
            .is_some_and(|w| w.destroy().is_ok())
    {
        return Ok(());
    }
    app.exit(0);
    Ok(())
}
#[cfg(target_os = "macos")]
mod dock {
    use super::*;
    use std::sync::OnceLock;

    static APP: OnceLock<AppHandle> = OnceLock::new();
    extern "C" {
        fn pilite_dock_update(
            bytes: *const u8,
            len: usize,
            action: extern "C" fn(*const std::ffi::c_char),
        );
    }

    extern "C" fn select(id: *const std::ffi::c_char) {
        let Some(app) = APP.get() else { return };
        // AppKit passes the menu item's UTF-8 identifier for this call only.
        let Ok(id) = unsafe { std::ffi::CStr::from_ptr(id) }.to_str() else {
            return;
        };
        show(app);
        let _ = app.emit("tray-action", id);
    }

    pub fn update(app: &AppHandle, labels: &[String; 5], recent: &[Recent]) -> Result<()> {
        APP.get_or_init(|| app.clone());
        let data = serde_json::to_vec(&serde_json::json!({
            "new": labels[1], "recent": labels[3], "more": labels[4], "rows": recent,
        }))
        .map_err(err)?;
        app.run_on_main_thread(move || {
            // The native menu copies the data before returning.
            unsafe { pilite_dock_update(data.as_ptr(), data.len(), select) };
        })
        .map_err(err)
    }
}

pub fn init(app: &AppHandle) -> tauri::Result<()> {
    let tray = TrayIconBuilder::with_id("main");
    // AppKit tints the 18 pt tile while the Pi cutout shows the menu bar through it.
    #[cfg(target_os = "macos")]
    let tray = tray.icon_templated(tauri::include_image!("../assets/tray-macos.png"));
    #[cfg(not(target_os = "macos"))]
    let tray = match app.default_window_icon().cloned() {
        Some(icon) => tray.icon_templated(icon),
        None => return Ok(()),
    };
    tray.tooltip("PiLite")
        .show_menu_on_left_click(cfg!(target_os = "macos"))
        .on_menu_event(|app, event| {
            show(app);
            let _ = app.emit("tray-action", event.id().as_ref());
        })
        .on_tray_icon_event(|tray, event| {
            if cfg!(target_os = "macos") {
                return;
            }
            if matches!(
                event,
                TrayIconEvent::Click {
                    button: MouseButton::Left,
                    button_state: MouseButtonState::Up,
                    ..
                }
            ) {
                show(tray.app_handle())
            }
        })
        .build(app)?;
    Ok(())
}
pub fn window_event(window: &tauri::Window, event: &tauri::WindowEvent) {
    if let tauri::WindowEvent::CloseRequested { api, .. } = event {
        if EXIT.load(Ordering::SeqCst) {
            return;
        }
        let hidden = READY.load(Ordering::SeqCst)
            && window.app_handle().tray_by_id("main").is_some()
            && window.hide().is_ok();
        if hidden || request_exit(window.app_handle()) {
            api.prevent_close()
        }
    }
}
