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
#[derive(serde::Deserialize)]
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
    text.replace('&', "&&")
}
#[test]
fn compact_tray_titles() {
    assert_eq!(menu_title(" A&B\t "), "A&&B");
    assert_eq!(menu_title(&"长".repeat(20)), "长".repeat(17) + "…");
    assert_eq!(menu_title(&"x".repeat(34)), "x".repeat(34));
}
#[tauri::command]
pub fn tray_menu(app: AppHandle, labels: [String; 3], recent: Vec<Recent>) -> Result<()> {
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
    for row in recent.into_iter().take(12) {
        if uuid::Uuid::parse_str(&row.id).is_ok() {
            add(&row.id, &menu_title(&row.title))?;
        }
    }
    menu.append(&PredefinedMenuItem::separator(&app).map_err(err)?)
        .map_err(err)?;
    add("exit", &labels[2])?;
    icon.set_menu(Some(menu)).map_err(err)?;
    READY.store(true, Ordering::SeqCst);
    Ok(())
}
#[tauri::command]
pub fn quit(app: AppHandle, restart_update: Option<bool>) {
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
        return;
    }
    app.exit(0)
}
pub fn init(app: &AppHandle) -> tauri::Result<()> {
    let Some(icon) = app.default_window_icon().cloned() else {
        return Ok(());
    };
    TrayIconBuilder::with_id("main")
        .icon_templated(icon)
        .tooltip("PiLite")
        .show_menu_on_left_click(false)
        .on_menu_event(|app, event| {
            show(app);
            let _ = app.emit("tray-action", event.id().as_ref());
        })
        .on_tray_icon_event(|tray, event| {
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
