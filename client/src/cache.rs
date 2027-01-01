//! Only disposable tool output and WebView caches. Never clear browsing data
//! wholesale: Local Storage contains the project and conversation indexes.
use crate::{err, storage, Result};
use std::{
    fs::{self, File},
    io,
    path::{Path, PathBuf},
};
use tauri::{AppHandle, Manager};
use uuid::Uuid;

// A unique, marked directory per child. Hold the lock until the process tree
// has stopped. Another instance (or the Clear button) can only reap idle runs.
pub fn tool_temp(root: &Path) -> Result<(PathBuf, File)> {
    let temp = storage::directory(root.join("temp"), true)?;
    let id = Uuid::new_v4();
    let path = temp.join(format!("pilite-{id}"));
    fs::create_dir(&path).map_err(err)?;
    let path = storage::directory(path, false)?;
    // Publish the marker only after locking, even if another instance is
    // sweeping this root while the agent starts.
    let creating = path.join(".creating");
    let lease = File::create_new(&creating).map_err(err)?;
    lease.try_lock().map_err(err)?;
    fs::rename(creating, path.join(format!(".{id}.lock"))).map_err(err)?;
    Ok((path, lease))
}

#[derive(Default)]
struct Scan {
    bytes: u64,
    partial: bool,
}

impl Scan {
    // Check the entire path, not just the final directory: Default or temp
    // may have been replaced by a junction since the app was launched.
    fn entries(&mut self, dir: &Path) -> Vec<(PathBuf, fs::Metadata)> {
        if matches!(dir.symlink_metadata(), Err(e) if e.kind() == io::ErrorKind::NotFound) {
            return vec![];
        }
        let Ok(entries) =
            storage::directory(dir.to_owned(), false).and_then(|p| fs::read_dir(p).map_err(err))
        else {
            self.partial = true;
            return vec![];
        };
        entries
            .filter_map(
                |entry| match entry.and_then(|e| Ok((e.path(), e.metadata()?))) {
                    Ok((path, meta)) if !storage::linked(&meta) => Some((path, meta)),
                    _ => {
                        self.partial = true;
                        None
                    }
                },
            )
            .collect()
    }

    fn file(&mut self, path: &Path, size: u64, clean: bool) {
        if clean {
            match fs::remove_file(path) {
                Ok(()) => return,
                Err(e) if e.kind() == io::ErrorKind::NotFound => return,
                Err(_) => self.partial = true,
            }
        }
        self.bytes = self.bytes.saturating_add(size);
    }

    fn tree(&mut self, dir: &Path, clean: bool, marker: Option<&Path>, depth: u8) {
        if depth == 0 {
            self.partial = true;
            return;
        }
        for (path, meta) in self.entries(dir) {
            if meta.is_dir() {
                self.tree(&path, clean, None, depth - 1);
                if clean {
                    let _ = fs::remove_dir(path);
                }
            } else if meta.is_file() && Some(path.as_path()) != marker {
                self.file(&path, meta.len(), clean);
            }
        }
    }

    fn run(&mut self, path: &Path, id: Uuid, clean: bool) {
        let marker = path.join(format!(".{id}.lock"));
        if storage::directory(path.to_owned(), false).is_err()
            || !marker
                .symlink_metadata()
                .is_ok_and(|m| m.is_file() && !storage::linked(&m) && m.len() == 0)
        {
            return;
        }
        let lease = clean
            .then(|| File::options().read(true).write(true).open(&marker).ok())
            .flatten()
            .filter(|file| file.try_lock().is_ok());
        self.tree(path, lease.is_some(), Some(&marker), 48);
        // Retain the marker if anything was busy, linked or unreadable, so a
        // later clean can retry without ever taking ownership of unknown files.
        if lease.is_some() && fs::read_dir(path).is_ok_and(|mut items| items.nth(1).is_none()) {
            drop(lease);
            if fs::remove_file(&marker).is_ok() {
                let _ = fs::remove_dir(path);
            }
        }
    }

    // Older versions shared temp with arbitrary files. Only match Node's
    // versioned bytecode files and Pi's random 8-byte output names there.
    fn legacy_node(&mut self, path: &Path, clean: bool) {
        for (version, meta) in self.entries(path) {
            let name = version.file_name().unwrap().to_string_lossy();
            let Some((node, hash)) = name.rsplit_once('-') else {
                continue;
            };
            if !meta.is_dir()
                || !hex(hash, 8)
                || !node
                    .strip_prefix('v')
                    .and_then(|n| n.split_once('-'))
                    .is_some_and(|(v, arch)| {
                        matches!(arch, "x64" | "arm64")
                            && v.split('.').count() == 3
                            && v.split('.').all(|n| n.parse::<u32>().is_ok())
                    })
            {
                continue;
            }
            for (file, meta) in self.entries(&version) {
                if meta.is_file() && hex(&file.file_name().unwrap().to_string_lossy(), 8) {
                    self.file(&file, meta.len(), clean);
                }
            }
            if clean {
                let _ = fs::remove_dir(version);
            }
        }
        if clean {
            let _ = fs::remove_dir(path);
        }
    }
}

fn hex(name: &str, len: usize) -> bool {
    name.len() == len && name.bytes().all(|c| c.is_ascii_hexdigit())
}

fn tools(root: &Path, clean: bool) -> Scan {
    let mut scan = Scan::default();
    let temp = root.join("temp");
    // Non-installed builds can point at an existing, non-dedicated folder.
    // There only the explicitly leased subdirectories belong to PiLite.
    let dedicated = root.join(".pilite-id").is_file() || root.join("chat-root.json").is_file();
    for (path, meta) in scan.entries(&temp) {
        let name = path.file_name().unwrap().to_string_lossy();
        if meta.is_dir() {
            if let Some(id) = name
                .strip_prefix("pilite-")
                .and_then(|s| Uuid::parse_str(s).ok())
            {
                if name == format!("pilite-{id}") {
                    scan.run(&path, id, clean);
                }
            } else if dedicated && name == "node-compile-cache" {
                scan.legacy_node(&path, clean);
            }
        } else if dedicated
            && meta.is_file()
            && name
                .strip_suffix(".log")
                .and_then(|s| s.rsplit_once('-'))
                .is_some_and(|(prefix, id)| {
                    matches!(prefix, "pi-bash" | "pi-powershell" | "pi-output") && hex(id, 16)
                })
        {
            scan.file(&path, meta.len(), clean);
        }
    }
    scan
}

pub fn cleanup_tools() {
    if let Some(root) = storage::initialized() {
        tools(root, true);
    }
}

// No profile path comes from the webview. Do not touch overridden/shared profiles.
pub fn profile(app: &AppHandle) -> Option<PathBuf> {
    if !cfg!(windows) || std::env::var_os("WEBVIEW2_USER_DATA_FOLDER").is_some() {
        return None;
    }
    Some(app.path().app_local_data_dir().ok()?.join("EBWebView"))
}

#[cfg(any(test, not(target_os = "macos")))]
fn web_cache(dir: &Path, clean: bool) -> Scan {
    let mut scan = Scan::default();
    for name in [
        "Default/Cache",
        "Default/Code Cache",
        "Default/GPUCache",
        "Default/DawnGraphiteCache",
        "Default/DawnWebGPUCache",
        "ShaderCache",
        "GPUPersistentCache",
    ] {
        scan.tree(&dir.join(name), clean, None, 12);
    }
    scan
}

// Chromium's disk indexes must not be edited under a running browser. Only
// sweep before window creation / after teardown, with an exclusive handle.
pub fn cleanup_offline(profile: Option<&Path>, exiting: bool) {
    #[cfg(windows)]
    if let Some(dir) = profile {
        use std::os::windows::fs::OpenOptionsExt;
        if storage::directory(dir.to_owned(), false).is_err() {
            return;
        }
        let mut options = File::options();
        options
            .read(true)
            .write(true)
            .share_mode(0)
            .custom_flags(0x0020_0000) // FILE_FLAG_OPEN_REPARSE_POINT
            .create(true)
            .truncate(false);
        // WebView2 shuts down out-of-process. Never delay startup or wait
        // indefinitely for another PiLite window using the same profile.
        let retries = if exiting { 15 } else { 0 };
        for attempt in 0..=retries {
            match options.open(dir.join("lockfile")) {
                Ok(_guard) => {
                    web_cache(dir, true);
                    return;
                }
                Err(e) if attempt < retries && matches!(e.raw_os_error(), Some(5 | 32)) => {
                    std::thread::sleep(std::time::Duration::from_millis(50));
                }
                Err(_) => return,
            }
        }
    }
    #[cfg(not(windows))]
    let _ = (profile, exiting);
}

// The live profile is only touched via the WebView2 disk-cache API. In
// particular, never call clear_all_browsing_data or clear DOM storage.
#[cfg(windows)]
async fn clear_live(app: &AppHandle) -> bool {
    use webview2_com::{ClearBrowsingDataCompletedHandler, Microsoft::Web::WebView2::Win32::*};
    use windows_core::Interface;
    let Some(window) = app.get_webview_window("main") else {
        return false;
    };
    let (tx, rx) = tokio::sync::oneshot::channel();
    let result = window.with_webview(move |view| {
        let done = ClearBrowsingDataCompletedHandler::create(Box::new(move |status| {
            let _ = tx.send(status.is_ok());
            Ok(())
        }));
        // COM calls and callback registration must stay on the window thread.
        unsafe {
            let _ = view
                .controller()
                .CoreWebView2()
                .and_then(|v| v.cast::<ICoreWebView2_13>())
                .and_then(|v| v.Profile())
                .and_then(|p| p.cast::<ICoreWebView2Profile2>())
                .and_then(|p| {
                    p.ClearBrowsingData(COREWEBVIEW2_BROWSING_DATA_KINDS_DISK_CACHE, &done)
                });
        }
    });
    result.is_ok()
        && matches!(
            tokio::time::timeout(std::time::Duration::from_secs(5), rx).await,
            Ok(Ok(true))
        )
}

#[cfg(target_os = "macos")]
async fn clear_live(app: &AppHandle) -> bool {
    use std::ffi::c_void;
    use tokio::sync::oneshot;
    extern "C" {
        fn pilite_clear_web_cache(
            view: *mut c_void,
            ctx: *mut c_void,
            done: extern "C" fn(*mut c_void),
        );
    }
    extern "C" fn complete(ctx: *mut c_void) {
        // WebKit invokes the completion handler once, including after a timeout.
        let tx = unsafe { Box::from_raw(ctx.cast::<oneshot::Sender<()>>()) };
        let _ = tx.send(());
    }
    let Some(window) = app.get_webview_window("main") else {
        return false;
    };
    let (tx, rx) = oneshot::channel::<()>();
    window
        .with_webview(move |view| {
            let ctx = Box::into_raw(Box::new(tx)).cast();
            unsafe { pilite_clear_web_cache(view.inner(), ctx, complete) };
        })
        .is_ok()
        && matches!(
            tokio::time::timeout(std::time::Duration::from_secs(5), rx).await,
            Ok(Ok(()))
        )
}

// WKWebsiteDataRecord has no public size API. Count only the app's network
// cache, never cookies, local storage, IndexedDB or other apps' WebKit data.
#[cfg(target_os = "macos")]
fn webkit_size(cache: &Path, webkit: &Path) -> Scan {
    let mut scan = Scan::default();
    for path in [
        cache.join("WebKit/NetworkCache"),
        webkit.join("WebsiteData/Default/NetworkCache"),
    ] {
        scan.tree(&path, false, None, 16);
    }
    scan
}

#[derive(serde::Serialize)]
pub struct CacheInfo {
    temp: u64,
    webview: Option<u64>,
    partial: bool,
}

#[tauri::command]
pub async fn cache_info(app: AppHandle, clean: bool) -> Result<CacheInfo> {
    let root = storage::initialized().ok_or("Storage not initialized")?;
    #[cfg(not(target_os = "macos"))]
    let profile = profile(&app);
    #[cfg(windows)]
    let failed = clean && profile.is_some() && !clear_live(&app).await;
    #[cfg(target_os = "macos")]
    let (cache, webkit, failed) = (
        app.path().app_cache_dir().map_err(err)?,
        app.path()
            .home_dir()
            .map_err(err)?
            .join("Library/WebKit")
            .join(&app.config().identifier),
        clean && !clear_live(&app).await,
    );
    #[cfg(not(any(windows, target_os = "macos")))]
    let failed = false;
    tokio::task::spawn_blocking(move || {
        let temp = tools(root, clean);
        #[cfg(not(target_os = "macos"))]
        let web = profile.map(|p| web_cache(&p, false));
        #[cfg(target_os = "macos")]
        let web = Some(webkit_size(&cache, &webkit));
        CacheInfo {
            temp: temp.bytes,
            webview: web.as_ref().map(|s| s.bytes),
            partial: failed || temp.partial || web.is_some_and(|s| s.partial),
        }
    })
    .await
    .map_err(err)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[cfg(target_os = "macos")]
    #[test]
    fn webkit_counts_only_scoped_network_cache_and_never_follows_links() {
        let root = tempfile::tempdir().unwrap();
        let root = root.path().canonicalize().unwrap();
        let folder = root.join("WebKit/NetworkCache/Version 16");
        fs::create_dir_all(&folder).unwrap();
        fs::write(folder.join("entry"), b"cache").unwrap();
        fs::write(root.join("WebKit/LocalStorage"), b"history").unwrap();
        std::os::unix::fs::symlink(root.join("WebKit/LocalStorage"), folder.join("alias")).unwrap();
        let scan = webkit_size(&root, &root);
        assert_eq!(scan.bytes, 5);
        assert!(scan.partial);
        assert_eq!(
            fs::read(root.join("WebKit/LocalStorage")).unwrap(),
            b"history"
        );
    }

    fn sandbox() -> (tempfile::TempDir, PathBuf) {
        let dir = tempfile::tempdir().unwrap();
        let root = dunce::canonicalize(dir.path()).unwrap();
        (dir, root)
    }
    fn put(dir: &Path, name: &str) -> PathBuf {
        let file = dir.join(name);
        fs::create_dir_all(file.parent().unwrap()).unwrap();
        fs::write(&file, "data").unwrap();
        file
    }

    #[test]
    fn reaps_only_idle_marked_runs_and_known_legacy_files() {
        let (_dir, root) = sandbox();
        let (live, lease) = tool_temp(&root).unwrap();
        let active = put(&live, "job/output.log");
        let (idle, old) = tool_temp(&root).unwrap();
        put(&idle, "node-compile-cache/old");
        drop(old); // Simulate a crash without an exit hook.
        let log = put(&root, "temp/pi-bash-0011223344556677.log");
        let bytecode = put(
            &root,
            "temp/node-compile-cache/v24.21.0-x64-964aae3f/00112233",
        );
        let protected = [
            put(&root, "sessions/chat.jsonl"),
            put(&root, "workspaces/picture.png"),
            put(&root, "temp/pi-bash-test.log"),
            put(&root, "temp/other/file"),
            put(
                &root,
                "temp/node-compile-cache/v24.21.0-x64-964aae3f/notes.txt",
            ),
            put(&root, &format!("temp/pilite-{}/keep", Uuid::new_v4())),
        ];
        assert_eq!(tools(&root, false).bytes, 8); // Unregistered custom root
        put(&root, ".pilite-id");
        assert_eq!(tools(&root, false).bytes, 16);
        assert!(log.exists() && idle.exists() && bytecode.exists());
        assert_eq!(tools(&root, true).bytes, 4);
        assert!(active.is_file());
        assert!(!log.exists() && !idle.exists() && !bytecode.exists());
        drop(lease);
        assert_eq!(tools(&root, true).bytes, 0);
        assert!(!live.exists());
        assert!(protected.iter().all(|p| p.is_file()));
    }

    #[test]
    fn webview_only_counts_and_removes_regenerable_caches() {
        let (_dir, root) = sandbox();
        let cache = put(&root, "Default/Cache/Cache_Data/f_1");
        let code = put(&root, "Default/Code Cache/js/item");
        let gpu = put(&root, "ShaderCache/data_0");
        let protected = [
            "Local State",
            "Default/Local Storage/leveldb/00001.ldb",
            "Default/Preferences",
            "Default/IndexedDB/keep",
            "Default/Network/Cookies",
            "Default/Other/Cache/file",
        ]
        .map(|name| put(&root, name));
        assert_eq!(web_cache(&root, false).bytes, 12);
        assert!(cache.exists() && code.exists() && gpu.exists());
        assert_eq!(web_cache(&root, true).bytes, 0);
        assert!(!cache.exists() && !code.exists() && !gpu.exists());
        assert!(protected.iter().all(|p| p.is_file()));
    }

    #[cfg(windows)]
    #[test]
    fn occupied_profile_is_untouched_until_next_sweep() {
        use std::os::windows::fs::OpenOptionsExt;
        let (_dir, root) = sandbox();
        let cache = put(&root, "Default/GPUCache/item");
        let lock = File::options()
            .write(true)
            .create_new(true)
            .share_mode(0)
            .open(root.join("lockfile"))
            .unwrap();
        cleanup_offline(Some(&root), false);
        assert!(cache.is_file());
        let shutdown = std::thread::spawn(move || {
            std::thread::sleep(std::time::Duration::from_millis(80));
            drop(lock);
        });
        cleanup_offline(Some(&root), true);
        shutdown.join().unwrap();
        assert!(!cache.exists());
    }

    #[test]
    fn never_follows_redirected_cache_or_temp_subtrees() {
        let (_dir, root) = sandbox();
        let target = root.join("workspaces");
        let keep = put(&target, "Cache/file");
        let (run, lease) = tool_temp(&root).unwrap();
        drop(lease);
        for link in [root.join("Default"), run.join("external")] {
            #[cfg(unix)]
            std::os::unix::fs::symlink(&target, &link).unwrap();
            #[cfg(windows)]
            assert!(std::process::Command::new("cmd.exe")
                .args(["/D", "/C", "mklink", "/J"])
                .arg(&link)
                .arg(&target)
                .output()
                .unwrap()
                .status
                .success());
        }
        assert_eq!(web_cache(&root, true).bytes, 0);
        assert_eq!(tools(&root, true).bytes, 0);
        assert!(keep.is_file());
        assert!(run.is_dir());
    }
}
