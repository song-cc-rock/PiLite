use crate::{data, err, Result};
use std::{
    fs,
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
fn child(base: &Path, name: &str) -> Result<PathBuf> {
    let path = base.join(name);
    if path.is_symlink() {
        return Err("Refusing linked session directory".into());
    }
    fs::create_dir_all(&path).map_err(err)?;
    if dunce::canonicalize(&path).map_err(err)? != path {
        return Err("Invalid session directory".into());
    }
    Ok(path)
}
fn copy_sessions(from: &Path, to: &Path) -> Result<()> {
    if !from.exists() || from == to {
        return Ok(());
    }
    for item in fs::read_dir(from).map_err(err)? {
        let item = item.map_err(err)?;
        let name = item.file_name();
        let text = name.to_string_lossy();
        if !item.file_type().map_err(err)?.is_file()
            || !text
                .strip_prefix("pi-")
                .and_then(|n| n.strip_suffix(".jsonl"))
                .is_some_and(|id| Uuid::parse_str(id).is_ok())
        {
            continue;
        }
        let target = to.join(&name);
        if target.is_symlink() {
            return Err("Refusing linked session file".into());
        }
        if target.exists() {
            if fs::read(&target).map_err(err)? != fs::read(item.path()).map_err(err)? {
                return Err(format!("会话文件冲突，未覆盖：{text}"));
            }
            continue;
        }
        let temp = to.join(format!("{}.tmp", Uuid::new_v4()));
        fs::copy(item.path(), &temp).map_err(err)?;
        fs::rename(temp, target).map_err(err)?;
    }
    Ok(())
}
// Switch only at next launch. Keep the old directory intact if any copy fails.
pub fn init(app: &AppHandle, requested: &str) -> Result<()> {
    if CHAT.get().is_some() {
        return Ok(());
    }
    let base = dunce::canonicalize(data(app)?).map_err(err)?;
    let marker = base.join("chat-root.json");
    let old: PathBuf = if marker.exists() {
        serde_json::from_slice(&fs::read(&marker).map_err(err)?).map_err(err)?
    } else {
        base.clone()
    };
    let next = if requested.is_empty() {
        base.clone()
    } else {
        dunce::canonicalize(requested).map_err(err)?
    };
    let sessions = child(&next, "sessions")?;
    if old != next {
        if !old.is_dir() {
            return Err(format!("历史目录不可用：{}", old.display()));
        }
        copy_sessions(&child(&old, "sessions")?, &sessions)?;
        crate::replace_file(
            &base,
            "chat-root.json",
            &serde_json::to_vec(&next).map_err(err)?,
        )?;
    }
    CHAT.set(next)
        .map_err(|_| "Storage already initialized".to_string())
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
    let path = dunce::canonicalize(dir.into_path().map_err(err)?).map_err(err)?;
    if path.to_string_lossy().starts_with(r"\\")
        || path.starts_with(app.path().resource_dir().map_err(err)?)
    {
        return Err("请选择程序目录以外的本地文件夹".into());
    }
    *PICKED.lock().map_err(err)? = Some(path.clone());
    Ok(Some(path))
}
#[tauri::command]
pub fn open_sessions(app: AppHandle) -> Result<()> {
    app.opener()
        .open_path(
            child(&root(&app)?, "sessions")?.to_string_lossy(),
            None::<String>,
        )
        .map_err(err)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn copy_is_non_destructive_and_resumable() {
        let dir = std::env::temp_dir().join(Uuid::new_v4().to_string());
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
        fs::write(dst.join(&name), "b").unwrap();
        assert!(copy_sessions(&src, &dst).is_err());
        assert_eq!(fs::read_to_string(src.join(&name)).unwrap(), "a");
        assert_eq!(fs::read_to_string(dst.join(&name)).unwrap(), "b");
        fs::remove_dir_all(dir).unwrap();
    }
}
