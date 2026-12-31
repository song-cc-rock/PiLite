use crate::{data, err, Result};
use std::{
    fs,
    io::{self, Read},
    path::{Path, PathBuf},
    sync::{Mutex, OnceLock},
};
use tauri::{AppHandle, Manager};
use tauri_plugin_dialog::DialogExt;
use tauri_plugin_opener::OpenerExt;
use uuid::Uuid;

static CHAT: OnceLock<PathBuf> = OnceLock::new();
static PICKED: Mutex<Option<PathBuf>> = Mutex::new(None);
pub fn root(app: &AppHandle) -> Result<PathBuf> {
    CHAT.get().cloned().map(Ok).unwrap_or_else(|| data(app))
}
pub fn initialized() -> Option<&'static Path> {
    CHAT.get().map(PathBuf::as_path)
}
pub(crate) fn linked(meta: &fs::Metadata) -> bool {
    #[cfg(windows)]
    {
        use std::os::windows::fs::MetadataExt;
        meta.file_attributes() & 0x400 != 0 // includes junctions
    }
    #[cfg(not(windows))]
    meta.is_symlink()
}

fn check_local(path: &Path) -> Result<()> {
    let name = path.to_string_lossy();
    if !path.is_absolute() || name.starts_with(r"\\") || name.starts_with("//") {
        return Err("请选择本地文件夹".into());
    }
    #[cfg(windows)]
    {
        use std::os::windows::ffi::OsStrExt;
        #[link(name = "kernel32")]
        extern "system" {
            fn GetDriveTypeW(root: *const u16) -> u32;
        }
        let drive: Vec<_> = path
            .ancestors()
            .last()
            .unwrap()
            .as_os_str()
            .encode_wide()
            .chain([0])
            .collect();
        if unsafe { GetDriveTypeW(drive.as_ptr()) } == 4 {
            return Err("请选择本地文件夹".into());
        }
    }
    Ok(())
}

fn selected(path: &Path, program: &Path) -> Result<PathBuf> {
    check_local(path)?;
    let path = dunce::canonicalize(path).map_err(err)?;
    check_local(&path)?;
    let program = dunce::canonicalize(program).map_err(err)?;
    if !path.is_dir() || path.starts_with(program) {
        return Err("请选择程序目录以外的本地文件夹".into());
    }
    Ok(path)
}

pub fn directory(path: PathBuf, create: bool) -> Result<PathBuf> {
    if create && !path.try_exists().map_err(err)? {
        fs::create_dir(&path).map_err(err)?;
    }
    let meta = path.symlink_metadata().map_err(err)?;
    if !meta.is_dir() || linked(&meta) || dunce::canonicalize(&path).map_err(err)? != path {
        return Err(format!("无效的对话数据目录：{}", path.display()));
    }
    Ok(path)
}

// A return to a previous root may find an older, append-only JSONL snapshot.
// Compare bytes in chunks so a large transcript needn't fit in memory.
fn matches_prefix(source: &Path, copy: &Path) -> io::Result<bool> {
    let mut left = fs::File::open(source)?;
    let mut right = fs::File::open(copy)?;
    let mut a = [0; 16384];
    let mut b = [0; 16384];
    let mut complete_line = false;
    loop {
        let n = right.read(&mut b)?;
        if n == 0 {
            // Do not replace an empty or truncated same-name file with a longer one.
            return Ok(complete_line || left.metadata()?.len() == right.metadata()?.len());
        }
        complete_line = b[n - 1] == b'\n';
        left.read_exact(&mut a[..n])?;
        if a[..n] != b[..n] {
            return Ok(false);
        }
    }
}

fn copy_session(source: &Path, target: &Path) -> Result<()> {
    let meta = source.symlink_metadata().map_err(err)?;
    if !meta.is_file() || linked(&meta) {
        return Err("Invalid session file".into());
    }
    let previous = match target.symlink_metadata() {
        Ok(old) => {
            if !old.is_file()
                || linked(&old)
                || old.len() > meta.len()
                || !matches_prefix(source, target).map_err(err)?
            {
                return Err(format!("会话文件冲突，未覆盖：{}", target.display()));
            }
            if old.len() == meta.len() {
                return Ok(());
            }
            Some(old.len())
        }
        Err(e) if e.kind() == io::ErrorKind::NotFound => None,
        Err(e) => return Err(err(e)),
    };
    let temp = target.with_extension(format!("{}.tmp", Uuid::new_v4()));
    let mut output = fs::File::create_new(&temp).map_err(err)?;
    let result = (|| -> io::Result<()> {
        let mut input = fs::File::open(source)?;
        let copied = io::copy(&mut input, &mut output)?;
        output.set_modified(meta.modified()?)?;
        output.sync_all()?;
        drop(output);
        if copied != meta.len()
            || source.metadata()?.len() != copied
            || !matches_prefix(source, &temp)?
        {
            return Err(io::Error::other("会话文件已更改，请重试"));
        }
        if let Some(length) = previous {
            let old = target.symlink_metadata()?;
            if linked(&old) || old.len() != length || !matches_prefix(&temp, target)? {
                return Err(io::Error::other("目标会话已更改，请重试"));
            }
        } else if target.try_exists()? {
            return Err(io::Error::other("目标会话已存在，请重试"));
        }
        fs::rename(&temp, target)
    })();
    if result.is_err() {
        let _ = fs::remove_file(temp);
    }
    result.map_err(err)
}

fn copy_sessions(from: &Path, to: &Path) -> Result<()> {
    for item in fs::read_dir(from).map_err(err)? {
        let item = item.map_err(err)?;
        let name = item.file_name();
        if name
            .to_string_lossy()
            .strip_prefix("pi-")
            .and_then(|n| n.strip_suffix(".jsonl"))
            .is_some_and(|id| id.len() == 36 && Uuid::parse_str(id).is_ok())
        {
            copy_session(&item.path(), &to.join(name))?;
        }
    }
    Ok(())
}

fn sessions(base: &Path, create: bool) -> Result<PathBuf> {
    directory(base.join("sessions"), create)
}

// 卸载时逐一核对登记和本地标记，避免误删改名、换盘或被替换的目录。
fn remember_root(base: &Path, root: &Path) -> Result<()> {
    let name = "chat-roots.json";
    let index = base.join(name);
    let mut roots: std::collections::BTreeMap<PathBuf, String> = if index.try_exists().map_err(err)? {
        serde_json::from_slice(&fs::read(index).map_err(err)?).map_err(err)?
    } else {
        Default::default()
    };
    let marker = root.join(".pilite-id");
    if marker.try_exists().map_err(err)? {
        if !linked(&marker.symlink_metadata().map_err(err)?)
            && roots.get(root) == Some(&fs::read_to_string(marker).map_err(err)?)
        {
            return Ok(());
        }
        return Err("此目录已由其他 PiLite 配置使用".into());
    }
    if fs::read_dir(root).map_err(err)?.next().is_some() {
        return Err(format!("请选择空的数据目录：{}", root.display()));
    }
    let id = Uuid::new_v4().to_string();
    roots.insert(root.to_owned(), id.clone());
    crate::replace_file(base, name, &serde_json::to_vec(&roots).map_err(err)?)?;
    crate::replace_file(root, ".pilite-id", id.as_bytes())
}

// 只有程序指定的默认 data 可以放在安装目录内。自选目录仍须通过路径检查。
fn switch_root(base: &Path, requested: &str, program: &Path, default: &Path) -> Result<PathBuf> {
    let marker = base.join("chat-root.json");
    let saved = marker.try_exists().map_err(err)?;
    let next = if requested.is_empty() {
        check_local(default)?;
        directory(default.to_owned(), true)?
    } else {
        // The picker persists a canonical path. Do not follow a replacement
        // junction into another directory when reopening a saved selection.
        let checked = selected(Path::new(requested), program)?;
        if checked != Path::new(requested) {
            return Err("请重新选择文件夹".into());
        }
        checked
    };
    // 首次使用直接在目标目录创建会话。已登记的旧目录离线时不能当成空目录。
    let old: PathBuf = if saved {
        serde_json::from_slice(&fs::read(&marker).map_err(err)?).map_err(err)?
    } else if base.join("sessions").try_exists().map_err(err)? {
        base.to_owned()
    } else {
        next.clone()
    };
    check_local(&old)?;
    if default != base && (next == default || next.ends_with("PiLite-Data")) {
        remember_root(base, &next)?;
    }
    let source = sessions(&old, !saved)?;
    if old != next {
        let target = sessions(&next, true)?;
        copy_sessions(&source, &target)?;
    }
    if !saved || old != next {
        crate::replace_file(
            base,
            "chat-root.json",
            &serde_json::to_vec(&next).map_err(err)?,
        )?;
    }
    Ok(next)
}

pub fn init(app: &AppHandle, requested: &str) -> Result<PathBuf> {
    let base = dunce::canonicalize(data(app)?).map_err(err)?;
    let program = dunce::canonicalize(app.path().resource_dir().map_err(err)?).map_err(err)?;
    let default = if cfg!(all(windows, not(debug_assertions))) {
        program.join("data")
    } else {
        base.clone()
    };
    if CHAT.get().is_none() {
        let next = switch_root(&base, requested, &program, &default)?;
        CHAT.set(next)
            .map_err(|_| "Storage already initialized".to_string())?;
        tauri::async_runtime::spawn_blocking(crate::cache::cleanup_tools);
    }
    Ok(default)
}
pub fn validate(app: &AppHandle, next: &str) -> Result<()> {
    if next.is_empty() {
        return Ok(());
    }
    let path = Path::new(next);
    if path == root(app)? || PICKED.lock().map_err(err)?.as_deref() == Some(path) {
        return Ok(());
    }
    Err("请重新选择文件夹".into())
}
#[tauri::command]
pub async fn choose_storage(app: AppHandle) -> Result<Option<PathBuf>> {
    let Some(dir) = app.dialog().file().blocking_pick_folder() else {
        return Ok(None);
    };
    let path = selected(
        &dir.into_path().map_err(err)?,
        &app.path().resource_dir().map_err(err)?,
    )?;
    // 为自选位置划出专属子目录，不接管已有的项目文件。
    #[cfg(all(windows, not(debug_assertions)))]
    let path = if path.ends_with("PiLite-Data") {
        path
    } else {
        directory(path.join("PiLite-Data"), true)?
    };
    *PICKED.lock().map_err(err)? = Some(path.clone());
    Ok(Some(path))
}
fn modified_ms(dir: &Path, id: &str) -> Result<Option<u64>> {
    if id.len() != 36 || Uuid::parse_str(id).is_err() {
        return Err("Invalid session".into());
    }
    let path = dir.join(format!("pi-{id}.jsonl"));
    let meta = match path.symlink_metadata() {
        Err(e) if e.kind() == io::ErrorKind::NotFound => return Ok(None),
        result => result.map_err(err)?,
    };
    if !meta.is_file() || linked(&meta) {
        return Err("Invalid session file".into());
    }
    let time = meta
        .modified()
        .map_err(err)?
        .duration_since(std::time::UNIX_EPOCH)
        .map_err(err)?;
    Ok(Some(time.as_millis() as u64))
}

#[tauri::command]
pub fn session_modified(app: AppHandle, id: String) -> Result<Option<u64>> {
    modified_ms(&sessions(&root(&app)?, false)?, &id)
}
#[tauri::command]
pub fn open_sessions(app: AppHandle) -> Result<()> {
    let dir = sessions(&root(&app)?, false)?;
    app.opener()
        .open_path(dir.to_string_lossy(), None::<String>)
        .map_err(err)
}

#[cfg(test)]
mod tests {
    use super::*;
    struct Sandbox(PathBuf);
    impl Sandbox {
        fn new() -> Self {
            let dir = std::env::temp_dir().join(Uuid::new_v4().to_string());
            fs::create_dir(&dir).unwrap();
            Self(dunce::canonicalize(dir).unwrap())
        }
        fn folder(&self, name: &str) -> PathBuf {
            let path = self.0.join(name);
            fs::create_dir(&path).unwrap();
            path
        }
    }
    impl Drop for Sandbox {
        fn drop(&mut self) {
            fs::remove_dir_all(&self.0).unwrap();
        }
    }

    #[test]
    fn copy_is_non_destructive_and_resumable() {
        let sandbox = Sandbox::new();
        let dir = &sandbox.0;
        let src = dir.join("src");
        let dst = dir.join("dst");
        fs::create_dir_all(&src).unwrap();
        fs::create_dir_all(&dst).unwrap();
        let name = format!("pi-{}.jsonl", Uuid::new_v4());
        fs::write(src.join(&name), "a").unwrap();
        fs::write(src.join("other"), "keep").unwrap();
        copy_sessions(&src, &dst).unwrap();
        copy_sessions(&src, &dst).unwrap();
        assert!(!dst.join("other").exists());
        fs::write(src.join(&name), "another").unwrap();
        assert!(copy_sessions(&src, &dst).is_err());
        assert_eq!(fs::read_to_string(dst.join(&name)).unwrap(), "a");
        fs::write(src.join(&name), "a").unwrap();
        fs::write(dst.join(&name), "b").unwrap();
        assert!(copy_sessions(&src, &dst).is_err());
        assert_eq!(fs::read_to_string(src.join(&name)).unwrap(), "a");
        assert_eq!(fs::read_to_string(dst.join(&name)).unwrap(), "b");
    }

    #[test]
    fn installed_data_is_separate_and_respects_a_custom_root() {
        let tmp = Sandbox::new();
        let base = tmp.folder("app-data");
        let program = tmp.folder("program");
        let data = program.join("data");
        let custom = tmp.folder("PiLite-Data");
        let boot = |path| switch_root(&base, path, &program, &data).unwrap();
        assert_eq!(boot(""), data);
        assert!(!base.join("sessions").exists());
        let file = format!("sessions/pi-{}.jsonl", Uuid::new_v4());
        fs::write(data.join(&file), "history\n").unwrap();
        assert_eq!(boot(custom.to_str().unwrap()), custom);
        assert_eq!(fs::read(custom.join(&file)).unwrap(), b"history\n");
        assert_eq!(boot(""), data);
        assert!(base.join("chat-root.json").is_file());
        assert!(selected(&data, &program).is_err());
        assert!(custom.join(".pilite-id").is_file());
        assert!(base.join("chat-roots.json").is_file());
        fs::write(custom.join(".pilite-id"), "other").unwrap();
        assert!(remember_root(&base, &custom).is_err());
    }

    #[test]
    fn restart_and_reset_keep_workspaces_and_last_activity() {
        let tmp = Sandbox::new();
        let base = tmp.folder("app-data");
        let program = tmp.folder("program");
        let next = tmp.folder("selected");
        assert_eq!(switch_root(&base, "", &program, &base).unwrap(), base);
        let id = Uuid::new_v4().to_string();
        let file = format!("pi-{id}.jsonl");
        let source = base.join("sessions").join(&file);
        fs::write(&source, "header\n").unwrap();
        let stamp = 1700000000000;
        fs::File::options()
            .write(true)
            .open(&source)
            .unwrap()
            .set_modified(std::time::UNIX_EPOCH + std::time::Duration::from_millis(stamp))
            .unwrap();
        fs::create_dir(base.join("workspaces")).unwrap();
        fs::write(base.join("workspaces/keep"), "project").unwrap();
        let switched = switch_root(&base, next.to_str().unwrap(), &program, &base).unwrap();
        let dir = sessions(&switched, false).unwrap();
        assert_eq!(dir, next.join("sessions"));
        assert_eq!(modified_ms(&dir, &id).unwrap(), Some(stamp));
        assert_eq!(
            modified_ms(&dir, &Uuid::new_v4().to_string()).unwrap(),
            None
        );
        assert!(modified_ms(&dir, "../workspaces/keep").is_err());
        assert!(!next.join("workspaces").exists());
        fs::write(dir.join(&file), "header\nentry\n").unwrap();
        assert_eq!(fs::read_to_string(&source).unwrap(), "header\n");
        assert_eq!(switch_root(&base, "", &program, &base).unwrap(), base);
        assert_eq!(fs::read_to_string(source).unwrap(), "header\nentry\n");
        assert_eq!(
            fs::read_to_string(dir.join(file)).unwrap(),
            "header\nentry\n"
        );
        assert_eq!(
            fs::read_to_string(base.join("workspaces/keep")).unwrap(),
            "project"
        );
    }

    #[test]
    fn interrupted_copy_conflict_and_offline_source_do_not_publish_target() {
        let tmp = Sandbox::new();
        let base = tmp.folder("app-data");
        let program = tmp.folder("program");
        let from = tmp.folder("from");
        let to = tmp.folder("to");
        let boot = |path: &Path| switch_root(&base, path.to_str().unwrap(), &program, &base);
        let marker = || {
            serde_json::from_slice::<PathBuf>(&fs::read(base.join("chat-root.json")).unwrap())
                .unwrap()
        };
        boot(&from).unwrap();
        let src = from.join("sessions");
        let dst = sessions(&to, true).unwrap();
        let one = format!("pi-{}.jsonl", Uuid::new_v4());
        let two = format!("pi-{}.jsonl", Uuid::new_v4());
        fs::write(src.join(&one), "already copied").unwrap();
        fs::write(src.join(&two), "original").unwrap();
        copy_session(&src.join(&one), &dst.join(&one)).unwrap();
        fs::write(dst.join("interrupted.tmp"), "partial").unwrap();
        fs::write(dst.join(&two), "conflict").unwrap();
        assert!(boot(&to).is_err());
        assert_eq!(marker(), from);
        assert_eq!(fs::read_to_string(dst.join(&two)).unwrap(), "conflict");
        fs::remove_file(dst.join(&two)).unwrap();
        fs::rename(&src, from.join("offline")).unwrap();
        assert!(boot(&to).is_err());
        assert!(!src.exists());
        assert_eq!(marker(), from);
        fs::rename(from.join("offline"), &src).unwrap();
        assert_eq!(boot(&to).unwrap(), to);
        assert_eq!(marker(), to);
        for file in [one, two] {
            assert_eq!(
                fs::read(src.join(&file)).unwrap(),
                fs::read(dst.join(&file)).unwrap()
            );
        }
    }

    #[test]
    fn reject_network_relative_and_program_directories_before_switch() {
        let tmp = Sandbox::new();
        let program = tmp.folder("program");
        let sub = tmp.folder("program/resources");
        let base = tmp.folder("app-data");
        for path in [r"\\host\share", "//host/share", "relative"] {
            assert!(check_local(Path::new(path)).is_err());
        }
        for path in [&program, &sub] {
            assert!(switch_root(&base, path.to_str().unwrap(), &program, &base).is_err());
            assert!(!path.join("sessions").exists());
        }
        assert!(!base.join("chat-root.json").exists());
    }
}
