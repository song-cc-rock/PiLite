use base64::{engine::general_purpose::STANDARD, Engine};
use serde::Deserialize;
use serde_json::{json, Value};
use std::{
    collections::{BTreeMap, HashSet, VecDeque},
    fs::{self, File},
    io::{self, Read, Write},
    path::{Path, PathBuf},
    process::{Command, Stdio},
    sync::Mutex,
    time::{Duration, Instant},
};
use tauri_plugin_dialog::{DialogExt, MessageDialogButtons};

const MB: usize = 1024 * 1024;
const INVALID: &str = "文件名无效或受保护";
const OUTSIDE: &str = "不能访问项目外的文件或链接。";
type Result<T> = std::result::Result<T, String>;

#[derive(Deserialize)]
#[serde(tag = "op", rename_all = "camelCase")]
pub enum Request {
    Index,
    SwitchBranch {
        name: String,
        current: String,
    },
    CreateBranch {
        name: String,
        current: String,
        base: Option<String>,
    },
    CreateWorktree {
        name: String,
        current: String,
        base: Option<String>,
        #[serde(default)]
        existing: bool,
    },
    OpenWorktree {
        path: String,
    },
    List {
        path: String,
        query: String,
        ignored: Option<HashSet<String>>,
        hidden: bool,
    },
    Read {
        path: String,
    },
    Patch {
        path: String,
    },
    Save {
        path: String,
        original: String,
        text: String,
    },
    Folder {
        path: String,
        name: String,
    },
    Rename {
        path: String,
        name: String,
    },
    Copy {
        path: String,
        snapshot: Option<CopySnapshot>,
    },
    Upload {
        path: String,
        data: String,
    },
    Recycle {
        path: String,
    },
}

#[tauri::command]
pub async fn workspace(app: tauri::AppHandle, root: String, request: Request) -> Result<Value> {
    tauri::async_runtime::spawn_blocking(move || {
        let root = crate::checked_root(&root)?.canonicalize().map_err(err)?;
        run(&root, request, Some(&app))
    })
    .await
    .map_err(err)?
}

fn err(e: impl std::fmt::Display) -> String {
    e.to_string()
}
fn valid(s: &str) -> bool {
    let upper = s
        .split('.')
        .next()
        .unwrap_or_default()
        .trim_end()
        .to_ascii_uppercase();
    let device = upper
        .strip_prefix("COM")
        .or_else(|| upper.strip_prefix("LPT"))
        .is_some_and(|n| n.chars().count() == 1 && "0123456789¹²³".contains(n));
    !(s.is_empty()
        || s.ends_with([' ', '.'])
        || s.eq_ignore_ascii_case(".git")
        || s.chars()
            .any(|c| c.is_control() || "<>:\"/\\|?*".contains(c))
        || device
        || matches!(
            upper.as_str(),
            "CON" | "CONIN$" | "CONOUT$" | "NUL" | "AUX" | "PRN"
        ))
}
fn link(m: &fs::Metadata) -> bool {
    #[cfg(windows)]
    {
        use std::os::windows::fs::MetadataExt;
        if m.file_attributes() & 0x400 != 0 {
            return true;
        }
    }
    m.is_symlink()
}

// IPC paths are slash-separated, relative to the approved root. Check every
// component, including Windows junctions, aliases and missing Git deletions.
fn resolve(root: &Path, path: &str, missing: bool) -> Result<PathBuf> {
    let mut p = root.to_owned();
    if path.is_empty() {
        return Ok(p);
    }
    for part in path.split('/') {
        if !valid(part) {
            return Err(INVALID.into());
        }
        p.push(part);
        match p.symlink_metadata() {
            Ok(m) => {
                if link(&m) || !(m.is_dir() || m.is_file()) {
                    return Err(OUTSIDE.into());
                }
                let full = p.canonicalize().map_err(err)?;
                if !full.starts_with(root)
                    || full
                        .file_name()
                        .and_then(|n| n.to_str())
                        .is_none_or(|n| !valid(n))
                {
                    return Err(OUTSIDE.into());
                }
            }
            Err(e) if missing && e.kind() == io::ErrorKind::NotFound => (),
            Err(e) => return Err(err(e)),
        }
    }
    Ok(p)
}
fn destination(dir: &Path, name: &str) -> Result<PathBuf> {
    if !valid(name) {
        return Err(INVALID.into());
    }
    let p = dir.join(name);
    match p.symlink_metadata() {
        Err(e) if e.kind() == io::ErrorKind::NotFound => Ok(p),
        Err(e) => Err(err(e)),
        Ok(_) => Err("已存在同名文件或文件夹".into()),
    }
}
fn read(path: &Path, max: usize) -> Result<Vec<u8>> {
    let f = File::open(path).map_err(err)?;
    let mut bytes = Vec::new();
    f.take(max as u64 + 1)
        .read_to_end(&mut bytes)
        .map_err(err)?;
    if bytes.len() > max {
        return Err(format!("文件超过 {} MB，无法在此打开。", max / MB));
    }
    Ok(bytes)
}
fn document(path: &Path) -> Result<Value> {
    let ext = path
        .extension()
        .and_then(|n| n.to_str())
        .unwrap_or("")
        .to_ascii_lowercase();
    let mime = match ext.as_str() {
        "jpg" | "jpeg" => "jpeg",
        "png" | "gif" | "bmp" | "webp" | "tiff" => &ext,
        "ico" => "x-icon",
        _ => "",
    };
    if !mime.is_empty() {
        let bytes = read(path, 20 * MB)?;
        return Ok(
            json!({"size":bytes.len(), "image":format!("data:image/{mime};base64,{}",STANDARD.encode(&bytes))}),
        );
    }
    let bytes = read(path, 2 * MB)?;
    let text = String::from_utf8(bytes).map_err(|_| "仅支持 UTF-8 文本。")?;
    if text.contains('\0') {
        return Err("此文件不是可编辑的 UTF-8 文本。".into());
    }
    Ok(json!({"size":text.len(), "text":text}))
}
fn save(path: &Path, original: String, text: String) -> Result<()> {
    if [text.as_str(), original.as_str()]
        .iter()
        .any(|value| value.len() > 2 * MB || value.contains('\0'))
    {
        return Err("仅支持不超过 2 MB 的 UTF-8 文本。".into());
    }
    let temp = path.with_file_name(format!(".pilite-{}.tmp", uuid::Uuid::new_v4()));
    let mut file = File::create_new(&temp).map_err(err)?;
    let result = (|| {
        let permissions = path.metadata().map_err(err)?.permissions();
        if permissions.readonly() {
            return Err("文件只读".into());
        }
        file.set_permissions(permissions).map_err(err)?;
        file.write_all(text.as_bytes()).map_err(err)?;
        file.sync_all().map_err(err)?;
        drop(file);
        // Keep the compared version open through replacement. Like WPF, permit
        // other readers and rename/delete, but reject concurrent writers.
        let mut options = File::options();
        options.read(true);
        #[cfg(windows)]
        {
            use std::os::windows::fs::OpenOptionsExt;
            options.share_mode(0x1 | 0x4); // FILE_SHARE_READ | FILE_SHARE_DELETE
        }
        let mut disk = options.open(path).map_err(err)?;
        let mut current = vec![0; original.len()];
        if disk.metadata().map_err(err)?.len() != original.len() as u64
            || disk.read_exact(&mut current).is_err()
            || current != original.as_bytes()
        {
            return Err("文件已被其他程序修改。请先复制当前内容，再重新打开文件。".into());
        }
        fs::rename(&temp, path).map_err(err)
    })();
    if result.is_err() {
        let _ = fs::remove_file(temp);
    }
    result
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum CopySnapshot {
    Text(String),
    Image(String),
}

// Only the native picker may supply this absolute destination, never IPC.
fn export_target(path: &Path) -> Result<PathBuf> {
    if !path.is_absolute() {
        return Err(OUTSIDE.into());
    }
    #[cfg(windows)]
    if !matches!(path.components().next(), Some(std::path::Component::Prefix(p)) if matches!(p.kind(), std::path::Prefix::Disk(_)))
    {
        return Err(OUTSIDE.into());
    }
    let dir = path.parent().ok_or(INVALID)?;
    for part in dir.ancestors() {
        if part
            .file_name()
            .is_some_and(|n| !n.to_str().is_some_and(valid))
            || link(&part.symlink_metadata().map_err(err)?)
        {
            return Err(OUTSIDE.into());
        }
    }
    let canonical = dir.canonicalize().map_err(err)?;
    if canonical
        .ancestors()
        .filter_map(Path::file_name)
        .any(|n| !n.to_str().is_some_and(valid))
    {
        return Err(OUTSIDE.into());
    }
    let name = path
        .file_name()
        .and_then(|n| n.to_str())
        .filter(|n| valid(n))
        .ok_or(INVALID)?;
    Ok(canonical.join(name))
}
fn export_copy(source: &Path, target: &Path, snapshot: Option<CopySnapshot>) -> Result<()> {
    let mut input: Box<dyn Read> = match snapshot {
        None => Box::new(File::open(source).map_err(err)?),
        Some(CopySnapshot::Text(text)) if text.len() <= 2 * MB && !text.contains('\0') => {
            Box::new(io::Cursor::new(text))
        }
        Some(CopySnapshot::Image(data)) if data.len() <= 28 * MB => {
            let bytes = STANDARD.decode(data).map_err(err)?;
            if bytes.len() > 20 * MB {
                return Err(INVALID.into());
            }
            Box::new(io::Cursor::new(bytes))
        }
        _ => return Err(INVALID.into()),
    };
    let target = export_target(target)?;
    let mut out = File::create_new(&target).map_err(|e| {
        if e.kind() == io::ErrorKind::AlreadyExists {
            "请选择新的文件名，不能覆盖已有文件。".into()
        } else {
            err(e)
        }
    })?;
    if let Err(e) = io::copy(&mut input, &mut out).and_then(|_| out.sync_all()) {
        drop(out);
        let _ = fs::remove_file(target);
        return Err(err(e));
    }
    Ok(())
}

fn run(root: &Path, request: Request, app: Option<&tauri::AppHandle>) -> Result<Value> {
    use Request::*;
    // Serialize mutations so concurrent IPC requests cannot overwrite each other.
    static WRITER: Mutex<()> = Mutex::new(());
    let mutation = !matches!(request, Index | List { .. } | Read { .. } | Patch { .. });
    let _guard = mutation.then(|| WRITER.lock().unwrap_or_else(|e| e.into_inner()));
    match request {
        Index => return Ok(index(root)),
        SwitchBranch { name, current } => return Git::checked(root)?.switch(&name, &current),
        CreateBranch { name, current, base } => {
            return Git::checked(root)?.create_branch(&name, &current, base.as_deref())
        }
        CreateWorktree { name, current, base, existing } => {
            return Git::checked(root)?.worktree(
                app.ok_or(OUTSIDE)?,
                TreeAction::Create(&name, &current, base.as_deref(), existing),
            )
        }
        OpenWorktree { path } => {
            return Git::checked(root)?.worktree(app.ok_or(OUTSIDE)?, TreeAction::Open(&path))
        }
        List {
            path,
            query,
            ignored,
            hidden,
        } => return list(root, path, query, ignored, hidden),
        Read { path } => return document(&resolve(root, &path, false)?),
        Patch { path } => return patch(root, &path),
        Folder { path, name } => {
            let dir = resolve(root, &path, false)?;
            fs::create_dir(destination(&dir, &name)?).map_err(err)?;
        }
        Upload { path, data } => {
            let (dir, name) = path.rsplit_once('/').unwrap_or(("", &path));
            let target = destination(&resolve(root, dir, false)?, name)?;
            if data.len() > 28 * MB {
                return Err("文件过大".into());
            }
            let bytes = STANDARD.decode(data).map_err(err)?;
            let mut out = File::create_new(&target).map_err(err)?;
            if let Err(e) = out.write_all(&bytes) {
                drop(out);
                let _ = fs::remove_file(target);
                return Err(err(e));
            }
        }
        Save {
            path,
            original,
            text,
        } => {
            if path.is_empty() {
                return Err(OUTSIDE.into());
            }
            save(&resolve(root, &path, false)?, original, text)?;
        }
        Rename { path, name } => {
            if path.is_empty() {
                return Err(OUTSIDE.into());
            }
            let p = resolve(root, &path, false)?;
            fs::rename(&p, destination(p.parent().ok_or(OUTSIDE)?, &name)?).map_err(err)?;
        }
        Copy { path, snapshot } => {
            use tauri::Manager;
            let app = app.ok_or(OUTSIDE)?;
            let source = resolve(root, &path, false)?;
            if !source.is_file() {
                return Err(INVALID.into());
            }
            let file = source.file_name().and_then(|n| n.to_str()).ok_or(INVALID)?;
            let (stem, ext) = file.split_at(file.rfind('.').unwrap_or(file.len()));
            let mut picker = app
                .dialog()
                .file()
                .set_title("另存为副本 / Save a copy")
                .set_file_name(format!("{stem}-copy{ext}"));
            if let Some(window) = app.get_webview_window("main") {
                picker = picker.set_parent(&window);
            }
            let Some(target) = picker.blocking_save_file() else {
                return Ok(Value::Bool(false));
            };
            // The project or source may have changed while the picker was open.
            let approved = crate::checked_root(dunce::simplified(root).to_str().ok_or(INVALID)?)?;
            if approved.canonicalize().map_err(err)? != root
                || !resolve(root, &path, false)?.is_file()
            {
                return Err(OUTSIDE.into());
            }
            export_copy(&source, &target.into_path().map_err(err)?, snapshot)?;
            return Ok(Value::Bool(true));
        }
        Recycle { path } => {
            if path.is_empty() {
                return Err(OUTSIDE.into());
            }
            trash::delete(resolve(root, &path, false)?).map_err(err)?;
        }
    }
    Ok(Value::Null)
}

fn generated(name: &str) -> bool {
    let n = name.to_ascii_lowercase();
    n.ends_with(".pyc")
        || matches!(
            n.as_str(),
            "node_modules"
                | ".next"
                | "dist"
                | "build"
                | "__pycache__"
                | ".turbo"
                | ".cache"
                | "coverage"
                | ".pytest_cache"
                | ".mypy_cache"
                | "target"
                | "vendor"
        )
}
fn list(
    root: &Path,
    path: String,
    query: String,
    ignored: Option<HashSet<String>>,
    hidden: bool,
) -> Result<Value> {
    let q = query.trim().replace('\\', "/").to_lowercase();
    let mut queue = VecDeque::from([path]);
    let mut rows = Vec::new();
    let started = Instant::now();
    'search: while let Some(parent) = queue.pop_front() {
        let entries = match resolve(root, &parent, false).and_then(|p| fs::read_dir(p).map_err(err))
        {
            Ok(entries) => entries,
            Err(e) if q.is_empty() || parent.is_empty() => return Err(e),
            Err(_) => continue,
        };
        for entry in entries.flatten() {
            let Ok(name) = entry.file_name().into_string() else {
                continue;
            };
            if !valid(&name) || name.eq_ignore_ascii_case(".DS_Store") {
                continue;
            }
            let rel = if parent.is_empty() {
                name.clone()
            } else {
                format!("{parent}/{name}")
            };
            let skip = ignored
                .as_ref()
                .map_or_else(|| generated(&name), |set| set.contains(&rel));
            if skip && !hidden {
                continue;
            }
            let Ok(meta) = entry.metadata() else { continue };
            if link(&meta) || !(meta.is_dir() || meta.is_file()) {
                continue;
            }
            if !q.is_empty() {
                if started.elapsed() > Duration::from_secs(12) {
                    return Err("搜索超时".into());
                }
                if meta.is_dir() {
                    queue.push_back(rel);
                    continue;
                }
                if !rel.to_lowercase().contains(&q) {
                    continue;
                }
            }
            rows.push((
                meta.is_file(),
                !name.to_lowercase().contains(&q),
                rel.to_lowercase(),
                rel,
                skip,
            ));
            if !q.is_empty() && rows.len() >= 100 {
                break 'search;
            }
        }
    }
    rows.sort_unstable();
    Ok(Value::Array(
        rows.into_iter()
            .map(|(file, _, _, path, ignored)| json!({"path":path,"dir":!file,"ignored":ignored}))
            .collect(),
    ))
}

struct Git<'a> {
    root: &'a Path,
    overrides: Vec<String>,
}
impl<'a> Git<'a> {
    fn new(root: &'a Path) -> Option<Self> {
        // Don't start Git for ordinary folders, even for a patch preview. On
        // macOS the git shim can prompt to install developer tools. A worktree
        // marker can be a file, and subfolders inherit their parent's repo.
        if !root.ancestors().any(|dir| dir.join(".git").exists()) {
            return None;
        }
        let mut git = Self {
            root,
            overrides: vec![],
        };
        // Do not let repository attributes run user-defined clean or smudge filters.
        let keys = git.call(&["config", "--null", "--name-only", "--list"])?;
        if keys.contains('\u{fffd}') {
            return None;
        }
        for key in keys.split('\0') {
            if key.starts_with("filter.")
                && (key.ends_with(".process")
                    || key.ends_with(".clean")
                    || key.ends_with(".smudge")
                    || key.ends_with(".required"))
            {
                if key.contains(['=', '\n', '\r']) {
                    return None;
                }
                git.overrides.push(format!(
                    "{key}={}",
                    if key.ends_with(".required") {
                        "false"
                    } else {
                        ""
                    }
                ));
            }
        }
        Some(git)
    }
    fn call(&self, args: &[&str]) -> Option<String> {
        self.execute(args, false)
    }
    fn execute(&self, args: &[&str], write: bool) -> Option<String> {
        let mut cmd = Command::new("git");
        // Neither inherit another checkout/index nor permit transport helpers.
        for (key, _) in std::env::vars_os() {
            if key
                .to_string_lossy()
                .to_ascii_uppercase()
                .starts_with("GIT_")
            {
                cmd.env_remove(key);
            }
        }
        #[cfg(windows)]
        {
            use std::os::windows::process::CommandExt;
            cmd.creation_flags(0x08000000);
        }
        #[cfg(test)]
        cmd.env("GIT_CONFIG_NOSYSTEM", "1").env(
            "GIT_CONFIG_GLOBAL",
            if cfg!(windows) { "NUL" } else { "/dev/null" },
        );
        cmd.current_dir(self.root)
            .stdin(Stdio::null())
            .stderr(Stdio::null())
            .stdout(Stdio::piped())
            .env("GIT_ALLOW_PROTOCOL", "")
            .env("LC_ALL", "C")
            .env("GIT_TERMINAL_PROMPT", "0")
            .env("GIT_NO_LAZY_FETCH", "1")
            .args([
                "--no-pager",
                "--no-optional-locks",
                "--literal-pathspecs",
                "-c",
                "core.fsmonitor=false",
                "-c",
                "core.hooksPath=/dev/null",
                "-c",
                "diff.autoRefreshIndex=false",
                "-c",
                "submodule.recurse=false",
                "-c",
                "gc.auto=0",
                "-c",
                "maintenance.auto=false",
            ]);
        for value in &self.overrides {
            cmd.arg("-c").arg(value);
        }
        // Never kill Git in the middle of updating an index or populating a tree.
        if write {
            return cmd
                .args(args)
                .stdout(Stdio::null())
                .status()
                .ok()?
                .success()
                .then(String::new);
        }
        let mut child = cmd.args(args).spawn().ok()?;
        let stream = child.stdout.take()?;
        let reader = std::thread::spawn(move || {
            let mut bytes = Vec::new();
            stream
                .take((16 * MB + 1) as u64)
                .read_to_end(&mut bytes)
                .ok()?;
            (bytes.len() <= 16 * MB).then(|| String::from_utf8_lossy(&bytes).into_owned())
        });
        let start = Instant::now();
        loop {
            match child.try_wait() {
                Ok(Some(status)) if status.success() => return reader.join().ok()?,
                Ok(Some(_)) => return None,
                Ok(None) if start.elapsed() < Duration::from_secs(10) => {
                    // Most queries finish in a few ms. Back off for large repos
                    // without paying a fixed 15 ms per command on small ones.
                    let delay = (start.elapsed().as_millis() as u64 + 1).min(15);
                    std::thread::sleep(Duration::from_millis(delay))
                }
                _ => {
                    let _ = child.kill();
                    let _ = child.wait();
                    return None;
                }
            }
        }
    }
}

fn safe_branch(name: &str) -> bool {
    name != "@" && !name.starts_with('-') && !name.contains("@{") && name.split('/').all(valid)
}

struct Tree {
    path: String,
    name: String,
    branch: Option<String>,
}
enum TreeAction<'a> {
    Open(&'a str),
    Create(&'a str, &'a str, Option<&'a str>, bool),
}
const REPO_ERROR: &str = "无法读取分支";

impl<'a> Git<'a> {
    fn checked(root: &'a Path) -> Result<Self> {
        let git = Self::new(root).ok_or(REPO_ERROR)?;
        // A selected subfolder must not authorize switching its parent repository.
        if git.repo_path("--show-toplevel")? != root {
            return Err(OUTSIDE.into());
        }
        Ok(git)
    }
    fn repo_path(&self, flag: &str) -> Result<PathBuf> {
        let output = self
            .call(&["rev-parse", "--path-format=absolute", flag])
            .ok_or(REPO_ERROR)?;
        let path = Path::new(output.trim_end_matches(['\r', '\n']));
        if !path.is_absolute() {
            return Err(OUTSIDE.into());
        }
        path.canonicalize().map_err(err)
    }
    fn current(&self) -> (Option<String>, String) {
        let branch = self
            .call(&["symbolic-ref", "HEAD"])
            .and_then(|s| s.trim().strip_prefix("refs/heads/").map(str::to_owned));
        let label = branch.clone().unwrap_or_else(|| {
            format!(
                "detached HEAD · {}",
                self.call(&["rev-parse", "--short", "HEAD"])
                    .unwrap_or_default()
                    .trim()
            )
        });
        (branch, label)
    }
    fn trees(&self) -> Result<Vec<Tree>> {
        let data = self
            .call(&["worktree", "list", "--porcelain", "-z"])
            .ok_or(REPO_ERROR)?;
        if data.contains('\u{fffd}') {
            return Err(OUTSIDE.into());
        }
        Ok(data
            .split("\0\0")
            .filter_map(|row| {
                let mut fields = row.split('\0');
                let path = fields.next()?.strip_prefix("worktree ")?;
                let head = fields.next()?.strip_prefix("HEAD ")?.get(..8)?;
                let branch = fields
                    .find_map(|s| s.strip_prefix("branch refs/heads/"))
                    .map(str::to_owned);
                let name = branch
                    .clone()
                    .unwrap_or_else(|| format!("detached HEAD · {head}"));
                Some(Tree {
                    path: path.into(),
                    name,
                    branch,
                })
            })
            .collect())
    }
    fn validate(&self, name: &str, current: &str) -> Result<()> {
        if !safe_branch(name)
            || !self
                .call(&["check-ref-format", "--branch", name])
                .is_some_and(|s| s.trim_end() == name)
        {
            return Err("分支名无效。".into());
        }
        if self.current().1 != current {
            return Err(REPO_ERROR.into());
        }
        Ok(())
    }
    fn base_commit(&self, base: Option<&str>, current: &str) -> Result<String> {
        let reference = match base {
            Some(name) => {
                self.validate(name, current)?;
                format!("refs/heads/{name}")
            }
            None => "HEAD".to_owned(),
        };
        self.call(&["rev-parse", "--verify", &format!("{reference}^{{commit}}")])
            .ok_or(REPO_ERROR.into())
    }
    fn create_branch(&self, name: &str, current: &str, base: Option<&str>) -> Result<Value> {
        self.validate(name, current)?;
        let commit = self.base_commit(base, current)?;
        self.execute(&["branch", "--", name, commit.trim()], true)
            .ok_or("创建分支失败")?;
        Ok(Value::Null)
    }
    fn switch(&self, name: &str, current: &str) -> Result<Value> {
        self.validate(name, current)?;
        let failure = "切换分支失败";
        self.call(&[
            "show-ref",
            "--verify",
            "--quiet",
            &format!("refs/heads/{name}"),
        ])
        .ok_or(failure)?;
        let status = self
            .call(&[
                "status",
                "--porcelain=v1",
                "-z",
                "--untracked-files=normal",
                "--ignore-submodules=none",
            ])
            .ok_or(failure)?;
        if !status.is_empty() {
            return Err("工作树有未提交的更改，请先提交或暂存到 stash。".into());
        }
        self.execute(
            &[
                "switch",
                "--no-guess",
                "--no-recurse-submodules",
                "--no-overwrite-ignore",
                "--",
                name,
            ],
            true,
        )
        .ok_or(failure)?;
        Ok(Value::Null)
    }
    fn worktree(&self, app: &tauri::AppHandle, action: TreeAction) -> Result<Value> {
        let Some(target) = self.select_tree(action, |title, path| {
            app.dialog().message(format!("{title}\n\n{path}\n\n信任并允许在此目录运行命令？\nTrust and allow commands in this directory?"))
                .buttons(MessageDialogButtons::OkCancel).blocking_show()
        })? else { return Ok(Value::Null) };
        let mut projects = crate::PROJECTS.lock().map_err(err)?;
        if !projects.contains(&target) {
            let mut updated = projects.clone();
            updated.insert(target.clone());
            crate::save_projects(app, &updated)?;
            *projects = updated;
        }
        Ok(json!(target))
    }
    fn select_tree(
        &self,
        action: TreeAction,
        confirm: impl FnOnce(&str, &str) -> bool,
    ) -> Result<Option<PathBuf>> {
        let trees = self.trees()?;
        let common = self.repo_path("--git-common-dir")?;
        // The webview may select a listed tree, never supply a destination directory.
        let (target, create) = match action {
            TreeAction::Open(path) => {
                let tree = trees.iter().find(|tree| tree.path == path).ok_or(OUTSIDE)?;
                (dunce::canonicalize(&tree.path).map_err(err)?, None)
            }
            TreeAction::Create(name, current, base, existing) => {
                self.validate(name, current)?;
                let refs = self
                    .call(&["for-each-ref", "--format=%(refname:strip=2)", "refs/heads/"])
                    .ok_or(REPO_ERROR)?;
                if refs.lines().any(|branch| branch == name) != existing
                    || (existing && (base.is_some() || trees.iter().any(|t| t.branch.as_deref() == Some(name))))
                {
                    return Err("分支名无效。".into());
                }
                // Keep canonical prefixes consistent inside resolve() on Windows.
                let main = Path::new(&trees.first().ok_or(REPO_ERROR)?.path)
                    .canonicalize()
                    .map_err(err)?;
                if main.join(".git").canonicalize().map_err(err)? != common {
                    return Err(OUTSIDE.into());
                }
                let folder = format!(
                    "{}-worktrees",
                    main.file_name().and_then(|n| n.to_str()).ok_or(INVALID)?
                );
                let parent = main.parent().ok_or(OUTSIDE)?;
                let dir = resolve(parent, &folder, true)?;
                let dir = dunce::simplified(&dir);
                let file = name.replace('/', "-");
                let path = destination(dir, &file)?;
                let source = if existing { Some(name) } else { base };
                let commit = self.base_commit(source, current)?;
                (path, Some((name, current, source, commit, existing)))
            }
        };
        let path = target.to_str().ok_or(INVALID)?;
        if !target.is_absolute() || path.chars().any(char::is_control) {
            return Err(INVALID.into());
        }
        // Opening a worktree grants project/process access. Require native consent
        // even if a compromised webview sends a direct workspace request.
        let title = match &create {
            Some((name, _, _, _, true)) => format!("为分支 {name} 创建工作树 / Create worktree"),
            Some((name, _, _, _, false)) => format!("创建分支 {name} 和工作树 / Create branch and worktree"),
            None => "打开工作树 / Open worktree".into(),
        };
        if !confirm(&title, path) {
            return Ok(None);
        }
        if let Some((name, current, source, commit, existing)) = create {
            self.validate(name, current)?;
            // The selected branch can advance while native consent is pending.
            if self.base_commit(source, current)? != commit {
                return Err(REPO_ERROR.into());
            }
            let dir = target.parent().ok_or(OUTSIDE)?;
            match fs::create_dir(dir) {
                Err(e) if e.kind() != io::ErrorKind::AlreadyExists => return Err(err(e)),
                _ => (),
            }
            if link(&dir.symlink_metadata().map_err(err)?)
                || dunce::canonicalize(dir).map_err(err)? != dir
            {
                return Err(OUTSIDE.into());
            }
            // Reserve a new empty directory; never reuse, prune or force a worktree.
            fs::create_dir(&target).map_err(err)?;
            let result = if existing {
                self.execute(&["worktree", "add", "--", path, name], true)
            } else {
                self.execute(&["worktree", "add", "-b", name, "--", path, commit.trim()], true)
            };
            if result.is_none() {
                let _ = fs::remove_dir(&target);
                return Err("创建工作树失败".into());
            }
        }
        let canonical = target.canonicalize().map_err(err)?;
        if dunce::canonicalize(&target).map_err(err)? != target
            || canonical == self.root
            || !self
                .trees()?
                .iter()
                .any(|t| Path::new(&t.path).canonicalize().ok().as_ref() == Some(&canonical))
            || Git::checked(&canonical)?.repo_path("--git-common-dir")? != common
        {
            return Err(OUTSIDE.into());
        }
        Ok(Some(target))
    }
}
fn index(root: &Path) -> Value {
    let Some(git) = Git::new(root) else {
        return Value::Null;
    };
    let Some(prefix) = git.call(&["rev-parse", "--show-prefix"]) else {
        return Value::Null;
    };
    let Some(status) = git.call(&[
        "status",
        "--porcelain=v1",
        "-z",
        "--untracked-files=all",
        "--ignored=matching",
        "--ignore-submodules=all",
        "--renames",
        "--",
        ".",
    ]) else {
        return Value::Null;
    };
    let mut changes = BTreeMap::new();
    let mut ignored = Vec::new();
    let mut rows = status.split('\0');
    while let Some(row) = rows.next() {
        let Some(pair) = row.get(..2) else { continue };
        let rename = pair.contains(['R', 'C']);
        if rename {
            rows.next();
        }
        let Some(path) = row
            .get(3..)
            .and_then(|s| s.strip_prefix(prefix.trim_end_matches(['\n', '\r'])))
        else {
            continue;
        };
        let path = path.trim_end_matches('/');
        if path
            .split('/')
            .any(|p| !valid(p) || p.eq_ignore_ascii_case(".DS_Store"))
        {
            continue;
        }
        if pair == "!!" {
            ignored.push(path);
            continue;
        }
        if row.ends_with('/') || resolve(root, path, true).is_err() {
            continue;
        }
        let mark = match pair {
            "??" => "?",
            "AA" | "DD" => "C",
            s if s.contains('U') => "C",
            s if s.contains('D') => "D",
            _ if rename => "R",
            s if s.contains('A') => "A",
            _ => "M",
        };
        changes.insert(path, mark);
    }
    // Get the checked-out branch in the same query as the tracking data.
    let refs = git
        .call(&[
            "for-each-ref",
            "--sort=refname",
            "--format=%(refname:strip=2)%09%(HEAD)%09%(upstream:track,nobracket)",
            "refs/heads/",
        ])
        .unwrap_or_default();
    let mut branches = BTreeMap::new();
    let mut head = None;
    for line in refs.lines() {
        let mut fields = line.splitn(3, '\t');
        if let (Some(name), Some(marker), Some(track)) =
            (fields.next(), fields.next(), fields.next())
        {
            if marker == "*" {
                head = Some(name.to_owned());
            }
            branches.insert(name, track.replace("ahead ", "↗ ").replace("behind ", "↙ "));
        }
    }
    // Unborn branches and detached HEAD don't have a matching local ref.
    let (branch, current) = head
        .map(|name| (None, name))
        .unwrap_or_else(|| git.current());
    if let Some(ref name) = branch {
        branches.entry(name).or_default();
    }
    let trees: Vec<_> = git
        .trees()
        .unwrap_or_default()
        .iter()
        .map(|tree| {
            // Don't access unrelated worktrees or removable volumes to render the menu.
            let current = dunce::simplified(Path::new(&tree.path)) == dunce::simplified(root);
            json!({"path":tree.path,"name":tree.name,"branch":tree.branch,"current":current})
        })
        .collect();
    let (mut added, mut deleted) = (0usize, 0usize);
    if !changes.is_empty() {
        let diff = if changes.values().all(|&mark| mark == "?") {
            None // Untracked files never appear in git diff.
        } else {
            git.call(&[
                "diff",
                "--numstat",
                "-z",
                "--relative",
                "--find-renames",
                "--no-ext-diff",
                "--no-textconv",
                "--ignore-submodules=all",
                "HEAD",
                "--",
                ".",
            ])
        };
        let mut rows = diff.as_deref().unwrap_or_default().split('\0');
        while let Some(row) = rows.next() {
            let mut fields = row.splitn(3, '\t');
            let (Some(a), Some(d), Some(mut path)) = (fields.next(), fields.next(), fields.next())
            else {
                continue;
            };
            if path.is_empty() {
                rows.next();
                path = rows.next().unwrap_or_default();
            }
            if changes.contains_key(path) {
                added += a.parse::<usize>().unwrap_or_default();
                deleted += d.parse::<usize>().unwrap_or_default();
            }
        }
        for (&path, &mark) in &changes {
            if diff.is_some() && mark != "?" {
                continue;
            }
            let Ok(p) = resolve(root, path, false) else {
                continue;
            };
            if let Ok(bytes) = read(&p, 256 * 1024) {
                if !bytes.is_empty() && !bytes.contains(&0) {
                    added += bytes.iter().filter(|b| **b == b'\n').count()
                        + usize::from(!bytes.ends_with(b"\n"));
                }
            }
        }
    }
    json!({"top":prefix.trim().is_empty(),"ignored":ignored,"changes":changes,"current":current,"branches":branches,"trees":trees,"added":added,"deleted":deleted})
}
fn patch(root: &Path, path: &str) -> Result<Value> {
    if path.is_empty() {
        return Err(INVALID.into());
    }
    let p = resolve(root, path, true)?;
    let Some(git) = Git::new(root) else {
        return Ok(Value::Null);
    };
    // Filtering by only the new path turns a rename into a whole-file
    // addition. Include its staged source, scoped to this approved folder.
    let renames = git.call(&[
        "diff",
        "--cached",
        "--name-status",
        "-z",
        "--relative",
        "--find-renames",
        "--diff-filter=R",
        "--no-ext-diff",
        "--no-textconv",
        "--ignore-submodules=all",
        "--",
        ".",
    ]);
    let mut args = vec![
        "-c",
        "core.quotePath=false",
        "diff",
        "--relative",
        "--find-renames",
        "--no-ext-diff",
        "--no-textconv",
        "--no-color",
        "--ignore-submodules=all",
        "HEAD",
        "--",
        path,
    ];
    let mut rows = renames
        .as_deref()
        .unwrap_or_default()
        .split_terminator('\0');
    while let (Some(kind), Some(from), Some(to)) = (rows.next(), rows.next(), rows.next()) {
        if kind.starts_with('R')
            && to == path
            && !from.is_empty()
            && resolve(root, from, true).is_ok()
        {
            args.push(from);
            break;
        }
    }
    let diff = git.call(&args);
    if let Some(s) = diff.as_ref().filter(|s| !s.is_empty()) {
        if s.len() > 2 * MB {
            return Err("文件过大".into());
        }
        return Ok(json!(s));
    }
    if p.is_file()
        && git
            .call(&[
                "status",
                "--porcelain=v1",
                "-z",
                "--ignore-submodules=all",
                "--",
                path,
            ])
            .is_some_and(|s| s.starts_with("??") || (diff.is_none() && s.starts_with('A')))
    {
        let bytes = read(&p, 2 * MB)?;
        if bytes.contains(&0) {
            return Ok(json!(format!("Binary files /dev/null and {path} differ\n")));
        }
        let text = String::from_utf8(bytes).map_err(|_| "仅支持 UTF-8 文本。")?;
        let mut patch = format!("+++ {path}\n");
        for line in text.split_inclusive('\n') {
            patch.push('+');
            patch.push_str(line);
        }
        return Ok(json!(patch));
    }
    Ok(Value::Null)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn names_and_boundaries() {
        for name in [
            "..", ".Git", "C:", "foo\\bar", "CON.txt", "nul ", "a.", "x:y", "LPT²",
        ] {
            assert!(!valid(name));
        }
        assert!(valid("中文.md"));
        let root = std::env::temp_dir().canonicalize().unwrap();
        for path in ["../x", "/x", "a//b", ".git/config", "D:/tmp"] {
            assert!(resolve(&root, path, true).is_err());
        }
        assert!(run(
            &root,
            Request::Recycle {
                path: String::new()
            },
            None
        )
        .is_err());
    }
    #[test]
    fn branch_path_boundaries() {
        for name in [
            "",
            "-f",
            "@",
            "@{-1}",
            "../dev",
            "dev//a",
            "d:/dev",
            "topic/.git",
            "topic/CON",
        ] {
            assert!(!safe_branch(name));
        }
        assert!(safe_branch("feat/中文-1"));
    }
    #[test]
    fn exports_are_create_only_and_preserve_loaded_bytes() {
        // macOS exposes temporary directories through the /var -> /private/var alias.
        let dir = dunce::canonicalize(std::env::temp_dir())
            .unwrap()
            .join(uuid::Uuid::new_v4().to_string());
        fs::create_dir_all(dir.join("sub")).unwrap();
        let source = dir.join("original");
        fs::write(&source, b"changed").unwrap();
        let target = dir.join("sub/copy");
        let text = "\u{feff}hello\r\n";
        export_copy(&source, &target, Some(CopySnapshot::Text(text.into()))).unwrap();
        assert!(export_copy(&source, &target, None).is_err());
        assert_eq!(fs::read(&target).unwrap(), text.as_bytes());
        assert!(export_copy(&source, &source, None).is_err());
        export_copy(&source, &dir.join("disk"), None).unwrap();
        assert_eq!(fs::read(dir.join("disk")).unwrap(), b"changed");
        fs::create_dir(dir.join(".git")).unwrap();
        assert!(export_target(&dir.join(".git/config")).is_err());
        assert!(export_target(Path::new("relative")).is_err());
        fs::remove_dir_all(dir).unwrap();
    }
    #[cfg(windows)]
    #[test]
    fn save_refuses_active_writer() {
        let path = std::env::temp_dir().join(uuid::Uuid::new_v4().to_string());
        let writer = File::create_new(&path).unwrap();
        assert!(save(&path, String::new(), "other".into()).is_err());
        drop(writer);
        assert_eq!(fs::metadata(&path).unwrap().len(), 0);
        fs::remove_file(path).unwrap();
    }
    #[test]
    fn text_preview_and_save_boundaries() {
        let dir = std::env::temp_dir().join(uuid::Uuid::new_v4().to_string());
        fs::create_dir(&dir).unwrap();
        let path = dir.join("test.md");
        let text = "\u{feff}中文\r\n";
        fs::write(&path, text).unwrap();
        assert_eq!(document(&path).unwrap()["text"], text);
        assert!(save(&path, text.into(), "nul\0".into()).is_err());
        assert!(save(&path, text.into(), "x".repeat(2 * MB + 1)).is_err());
        assert_eq!(fs::read(&path).unwrap(), text.as_bytes());
        for invalid in [0u8, 255] {
            fs::write(&path, [invalid]).unwrap();
            assert!(document(&path).is_err());
        }
        fs::write(&path, vec![b'x'; 2 * MB]).unwrap();
        assert_eq!(document(&path).unwrap()["size"], 2 * MB);
        fs::write(&path, vec![b'x'; 2 * MB + 1]).unwrap();
        assert!(document(&path).is_err());
        fs::remove_file(&path).unwrap();
        assert!(save(&path, String::new(), "new".into()).is_err());
        assert_eq!(fs::read_dir(&dir).unwrap().count(), 0);
        fs::remove_dir(dir).unwrap();
    }
    #[test]
    fn saves_check_snapshot() {
        let dir =
            std::env::temp_dir().join(format!("pilite-workspace-test-{}", std::process::id()));
        fs::create_dir(&dir).unwrap();
        let path = dir.join("test.txt");
        fs::write(&path, b"old").unwrap();
        assert!(save(&path, "OLD".into(), "bad".into()).is_err());
        assert_eq!(fs::read(&path).unwrap(), b"old");
        save(&path, "old".into(), "new".into()).unwrap();
        assert_eq!(fs::read(&path).unwrap(), b"new");
        fs::remove_dir_all(dir).unwrap();
    }
}

#[cfg(test)]
mod git_tests {
    use super::*;
    struct Repo(PathBuf);
    impl Drop for Repo {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(self.0.parent().unwrap());
        }
    }
    impl Repo {
        fn new() -> Self {
            let base = std::env::temp_dir().join(uuid::Uuid::new_v4().to_string());
            fs::create_dir(&base).unwrap();
            let root = base.join("隔离 repo");
            fs::create_dir(&root).unwrap();
            let repo = Self(root.canonicalize().unwrap());
            repo.git(&["init", "--template=", "-b", "main"]);
            repo.git(&["config", "user.name", "Test"]);
            repo.git(&["config", "user.email", "test@example.invalid"]);
            repo.git(&["config", "core.autocrlf", "false"]);
            repo
        }
        fn git(&self, args: &[&str]) {
            Git {
                root: &self.0,
                overrides: vec![],
            }
            .execute(args, true)
            .unwrap_or_else(|| panic!("git {args:?}"));
        }
        fn commit(&self) {
            self.git(&["add", "-A"]);
            self.git(&["commit", "-m", "test"]);
        }
    }

    #[test]
    fn read_without_git() {
        // Only the child has an empty search path: concurrent tests still use Git.
        if std::env::var_os("PILITE_TEST_NO_GIT").is_none() {
            let repo = Repo::new();
            fs::write(repo.0.join("file"), "中文").unwrap();
            // The Windows GNU test binary loads WebView2Loader from Cargo's PATH.
            let mut paths = vec![repo.0.clone()];
            if cfg!(windows) {
                paths.extend(
                    std::env::split_paths(&std::env::var_os("PATH").unwrap_or_default()).filter(
                        |dir| {
                            dir.join("WebView2Loader.dll").is_file()
                                && !dir.join("git.exe").exists()
                        },
                    ),
                );
            }
            let output = Command::new(std::env::current_exe().unwrap())
                .current_dir(&repo.0)
                .env("PATH", std::env::join_paths(paths).unwrap())
                .env("PILITE_TEST_NO_GIT", "1")
                .args(["--exact", "workspace::git_tests::read_without_git"])
                .output()
                .unwrap();
            assert!(
                output.status.success()
                    && String::from_utf8_lossy(&output.stdout).contains("1 passed"),
                "{output:?}"
            );
            return;
        }
        let root = std::env::current_dir().unwrap().canonicalize().unwrap();
        assert!(Git::new(&root).is_none());
        assert_eq!(run(&root, Request::Index, None).unwrap(), Value::Null);
        assert_eq!(
            run(
                &root,
                Request::Read {
                    path: "file".into()
                },
                None
            )
            .unwrap()["text"],
            "中文"
        );
    }

    #[test]
    fn plain_folders_skip_git_and_untracked_files_still_count() {
        let repo = Repo::new();
        let plain = repo.0.parent().unwrap();
        assert!(Git::new(plain).is_none());
        let root = &repo.0;
        fs::write(root.join("file"), "one\ntwo").unwrap();
        let state = index(root);
        assert_eq!(state["current"], "main");
        assert_eq!(state["added"], 2);
        assert_eq!(state["deleted"], 0);
    }

    #[test]
    fn changes_and_patches() {
        let repo = Repo::new();
        let root = &repo.0;
        fs::create_dir(root.join("src")).unwrap();
        for file in ["src/old", "delete", "edit", "stage"] {
            fs::write(root.join(file), file).unwrap();
        }
        fs::write(root.join("binary"), [0, 1]).unwrap();
        repo.commit();
        assert_eq!(index(root)["changes"], json!({}));
        repo.git(&["mv", "src/old", "src/新 名"]);
        fs::write(root.join("stage"), "new\nline\n").unwrap();
        repo.git(&["add", "stage"]);
        fs::remove_file(root.join("delete")).unwrap();
        fs::write(root.join("edit"), "modified\n").unwrap();
        fs::write(root.join("binary"), [0, 2]).unwrap();
        fs::write(root.join("src/new"), "one\n\n").unwrap();
        let data = index(root);
        assert_eq!(
            data["changes"],
            json!({"stage":"M","edit":"M","delete":"D","binary":"M","src/新 名":"R","src/new":"?"})
        );
        assert_eq!((&data["added"], &data["deleted"]), (&json!(5), &json!(3)));
        fs::write(root.join("untracked.bin"), [0, 255]).unwrap();
        assert!(patch(root, "untracked.bin")
            .unwrap()
            .as_str()
            .unwrap()
            .contains("Binary files"));
        let sub = index(&root.join("src"));
        assert_eq!(sub["changes"], json!({"新 名":"R","new":"?"}));
        assert_eq!(sub["top"], false);
        for (path, expected) in [
            ("delete", "-delete"),
            ("stage", "+line"),
            ("edit", "+modified"),
            ("binary", "Binary files"),
            ("src/新 名", "rename from src/old"),
            ("src/new", "+one\n+"),
        ] {
            let diff = patch(root, path).unwrap();
            assert!(diff.as_str().unwrap().contains(expected), "{diff}");
        }
    }

    #[test]
    fn branches_and_worktrees() {
        let repo = Repo::new();
        let root = &repo.0;
        assert_eq!(index(root)["branches"], json!({"main":""}));
        let git = Git::checked(root).unwrap();
        let create = TreeAction::Create("feat/中文", "main", None, false);
        assert!(git.select_tree(create, |_, _| true).is_err());
        fs::write(root.join("file"), "initial").unwrap();
        repo.commit();
        repo.git(&["branch", "base"]);
        repo.git(&["branch", "--set-upstream-to=base"]);
        fs::write(root.join("file"), "local").unwrap();
        repo.commit();
        assert_eq!(index(root)["branches"]["main"], "↗ 1");
        git.switch("base", "main").unwrap();
        assert_eq!(fs::read(root.join("file")).unwrap(), b"initial");
        fs::write(root.join("file"), "remote").unwrap();
        repo.commit();
        assert_eq!(index(root)["branches"]["main"], "↗ 1, ↙ 1");
        assert!(git.switch("main", "main").is_err());
        for bad in ["bad..name", "main", "../bad"] {
            assert!(git
                .select_tree(TreeAction::Create(bad, "base", None, false), |_, _| true)
                .is_err());
        }
        let create = || TreeAction::Create("feat/中文", "base", None, false);
        assert_eq!(git.select_tree(create(), |_, _| false).unwrap(), None);
        assert!(git
            .select_tree(create(), |_, _| {
                repo.git(&["commit", "--allow-empty", "-m", "advanced"]);
                true
            })
            .is_err());
        let target = git.select_tree(create(), |_, _| true).unwrap().unwrap();
        let linked_index = index(&target.canonicalize().unwrap());
        assert_eq!(linked_index["current"], "feat/中文");
        assert!(linked_index["trees"]
            .as_array()
            .unwrap()
            .iter()
            .any(|t| t["current"] == true && t["branch"] == "feat/中文"));
        let trees = git.trees().unwrap();
        let linked = trees.iter().find(|t| t.name == "feat/中文").unwrap();
        assert_eq!(
            git.select_tree(TreeAction::Open(&linked.path), |_, _| true)
                .unwrap(),
            Some(target.clone())
        );
        assert!(git.switch("feat/中文", "base").is_err());
        assert!(git
            .select_tree(TreeAction::Create("feat-中文", "base", None, false), |_, _| true)
            .is_err());
        assert_eq!(fs::read(target.join("file")).unwrap(), b"remote");
        repo.git(&["switch", "--detach"]);
        assert!(index(root)["current"]
            .as_str()
            .unwrap()
            .starts_with("detached HEAD · "));
    }

    #[test]
    fn create_branch_then_link_existing_without_switching() {
        let repo = Repo::new();
        let root = &repo.0;
        fs::write(root.join("file"), "original").unwrap();
        repo.commit();
        repo.git(&["branch", "base"]);
        fs::write(root.join("file"), "new").unwrap();
        repo.commit();
        let git = Git::checked(root).unwrap();
        git.create_branch("topic", "main", Some("base")).unwrap();
        assert_eq!(git.current().1, "main");
        assert_eq!(git.trees().unwrap().len(), 1);
        assert!(git.create_branch("topic", "main", None).is_err());
        assert!(git.create_branch("bad", "main", Some("../bad")).is_err());
        let existing = |name| TreeAction::Create(name, "main", None, true);
        assert!(git.select_tree(existing("main"), |_, _| true).is_err());
        assert!(git.select_tree(existing("missing"), |_, _| true).is_err());
        let target = git.select_tree(existing("topic"), |_, _| true).unwrap().unwrap();
        assert_eq!(fs::read(target.join("file")).unwrap(), b"original");
        assert_eq!(fs::read(root.join("file")).unwrap(), b"new");
        assert_eq!(index(&target.canonicalize().unwrap())["current"], "topic");
    }

    #[test]
    fn dirty_switch_preserves_disk() {
        let repo = Repo::new();
        let root = &repo.0;
        let file = root.join("file");
        fs::write(&file, "old").unwrap();
        fs::write(root.join("extra"), "tracked").unwrap();
        repo.commit();
        repo.git(&["branch", "other"]);
        fs::remove_file(root.join("extra")).unwrap();
        repo.commit();
        fs::create_dir(root.join("sub")).unwrap();
        assert!(Git::checked(&root.join("sub")).is_err());
        let switch = || {
            run(
                root,
                Request::SwitchBranch {
                    name: "other".into(),
                    current: "main".into(),
                },
                None,
            )
        };
        let extra = root.join("extra");
        fs::write(&extra, "keep").unwrap();
        assert!(switch().is_err());
        assert_eq!(fs::read(&extra).unwrap(), b"keep");
        fs::create_dir_all(root.join(".git/info")).unwrap();
        fs::write(root.join(".git/info/exclude"), "extra\n").unwrap();
        assert!(switch().is_err());
        assert_eq!(fs::read(&extra).unwrap(), b"keep");
        fs::remove_file(extra).unwrap();
        save(&file, "old".into(), "saved".into()).unwrap();
        assert!(switch().is_err());
        repo.git(&["add", "file"]);
        assert!(switch().is_err());
        assert_eq!(fs::read(&file).unwrap(), b"saved");
        assert_eq!(index(root)["current"], "main");
    }
}
