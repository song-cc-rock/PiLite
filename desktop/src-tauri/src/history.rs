use crate::{err, storage::root as data};
use chrono::{DateTime, FixedOffset, Local};
use serde_json::{json, Value};
use std::{
    collections::{HashMap, HashSet},
    fs::{self, File, Metadata, OpenOptions},
    io::{self, BufRead, BufReader, Seek, SeekFrom},
    path::Path,
};
use tauri::AppHandle;
use uuid::Uuid;

const INVALID: &str = "无法读取此 PiLite 会话。";
const EMPTY: &str = "此会话暂无可用消息。";
const LIMIT: usize = 40_000;

fn valid_id(id: &str) -> bool {
    id.len() == 36 && Uuid::parse_str(id).is_ok()
}

fn linked(meta: &Metadata) -> bool {
    #[cfg(windows)]
    {
        use std::os::windows::fs::MetadataExt;
        // Includes junctions as well as symbolic links.
        meta.file_attributes() & 0x400 != 0
    }
    #[cfg(not(windows))]
    meta.is_symlink()
}

#[cfg(windows)]
fn single_link(file: &File) -> bool {
    use std::{ffi::c_void, os::windows::io::AsRawHandle};
    #[link(name = "kernel32")]
    extern "system" {
        fn GetFileInformationByHandleEx(
            handle: *mut c_void,
            class: i32,
            info: *mut c_void,
            size: u32,
        ) -> i32;
    }
    // FILE_STANDARD_INFO: two LARGE_INTEGERs followed by DWORD NumberOfLinks.
    let mut info = [0u64; 3];
    let ok = unsafe {
        GetFileInformationByHandleEx(file.as_raw_handle(), 1, info.as_mut_ptr().cast(), 24)
    };
    ok != 0 && info[2] as u32 == 1
}

#[cfg(unix)]
fn single_link(file: &File) -> bool {
    use std::os::unix::fs::MetadataExt;
    file.metadata().is_ok_and(|m| m.nlink() == 1)
}

fn check_dir(dir: &Path) -> io::Result<()> {
    for part in dir.ancestors().collect::<Vec<_>>().into_iter().rev() {
        let meta = part.symlink_metadata()?;
        if !meta.is_dir() || linked(&meta) {
            return Err(io::Error::other(INVALID));
        }
    }
    Ok(())
}

fn open(dir: &Path, id: &str) -> Result<BufReader<File>, String> {
    if !valid_id(id) {
        return Err(INVALID.into());
    }
    check_dir(dir).map_err(err)?;
    let path = dir.join(format!("pi-{id}.jsonl"));
    let meta = path.symlink_metadata().map_err(err)?;
    if !meta.is_file() || linked(&meta) {
        return Err(INVALID.into());
    }
    let mut options = OpenOptions::new();
    options.read(true);
    #[cfg(windows)]
    {
        use std::os::windows::fs::OpenOptionsExt;
        options.custom_flags(0x0020_0000); // FILE_FLAG_OPEN_REPARSE_POINT
    }
    let file = options.open(path).map_err(err)?;
    let opened = file.metadata().map_err(err)?;
    if !opened.is_file() || linked(&opened) || !single_link(&file) {
        return Err(INVALID.into());
    }
    #[cfg(unix)]
    {
        use std::os::unix::fs::MetadataExt;
        if (meta.dev(), meta.ino()) != (opened.dev(), opened.ino()) {
            return Err(INVALID.into());
        }
    }
    Ok(BufReader::new(file))
}

#[derive(Default)]
struct Activity {
    daily: HashMap<String, i64>,
    longest: f64,
    seen: HashSet<(String, DateTime<FixedOffset>)>,
}

impl Activity {
    fn scan(&mut self, reader: impl BufRead) {
        let mut started = None;
        for line in reader.lines().map_while(Result::ok) {
            if !["\"usage\"", "\"user\"", "\"stopReason\""]
                .iter()
                .any(|s| line.contains(*s))
            {
                continue;
            }
            let Ok(row) = serde_json::from_str::<Value>(&line) else {
                continue;
            };
            let Some(at) = row["timestamp"]
                .as_str()
                .and_then(|s| DateTime::parse_from_rfc3339(s).ok())
            else {
                continue;
            };
            let usage = match row["type"].as_str() {
                Some("message") => {
                    let msg = &row["message"];
                    let role = msg["role"].as_str();
                    let time = msg["timestamp"].as_i64();
                    if role == Some("user") {
                        started = Some(time.unwrap_or_else(|| at.timestamp_millis()));
                    }
                    match msg["stopReason"].as_str() {
                        Some("stop") if role == Some("assistant") => {
                            if let Some(start) = started.take() {
                                let end = match (time, msg["durationMs"].as_f64()) {
                                    (Some(t), Some(ms)) => t as f64 + ms,
                                    _ => at.timestamp_millis() as f64,
                                };
                                let elapsed = end - start as f64;
                                if elapsed < i64::MAX as f64 / 10_000.0 {
                                    self.longest = self.longest.max(elapsed);
                                }
                            }
                        }
                        Some("error" | "aborted" | "length") => started = None,
                        _ => {}
                    }
                    if !matches!(role, Some("assistant" | "toolResult")) {
                        continue;
                    }
                    &msg["usage"]
                }
                Some("usage" | "compaction" | "branch_summary") => &row["usage"],
                _ => continue,
            };
            let tokens = ["input", "output", "cacheRead", "cacheWrite"]
                .into_iter()
                .map(|k| usage[k].as_i64().unwrap_or_default())
                .fold(0, i64::saturating_add);
            if tokens <= 0 {
                continue;
            }
            // Forks retain both the entry ID and the original instant.
            if let Some(id) = row["id"].as_str() {
                if !self.seen.insert((id.to_owned(), at)) {
                    continue;
                }
            }
            let day = at.with_timezone(&Local).date_naive().to_string();
            let total = self.daily.entry(day).or_default();
            *total = total.saturating_add(tokens);
        }
    }
}

fn activity_in(dir: &Path) -> Result<Value, String> {
    let mut stats = Activity::default();
    match check_dir(dir) {
        Err(e) if e.kind() == io::ErrorKind::NotFound => {}
        Err(e) => return Err(err(e)),
        Ok(()) => {
            for entry in fs::read_dir(dir).map_err(err)?.flatten() {
                let name = entry.file_name();
                let Some(id) = name
                    .to_str()
                    .and_then(|s| s.strip_prefix("pi-"))
                    .and_then(|s| s.strip_suffix(".jsonl"))
                else {
                    continue;
                };
                if let Ok(reader) = open(dir, id) {
                    stats.scan(reader);
                }
            }
        }
    }
    Ok(json!({"daily":stats.daily, "longestTaskMs":stats.longest}))
}

#[tauri::command]
pub async fn activity(app: AppHandle) -> Result<Value, String> {
    let dir = data(&app)?.join("sessions");
    tokio::task::spawn_blocking(move || activity_in(&dir))
        .await
        .map_err(err)?
}

fn identity(reader: &mut impl BufRead) -> Result<String, String> {
    let mut line = String::new();
    reader.read_line(&mut line).map_err(err)?;
    let header: Value =
        serde_json::from_str(line.trim_start_matches('\u{feff}')).map_err(|_| INVALID)?;
    let id = header["id"].as_str().ok_or(INVALID)?;
    if header["type"] != "session" || header["version"] != 3 || !valid_id(id) {
        return Err(INVALID.into());
    }
    Ok(id.to_owned())
}

#[tauri::command]
pub fn session_identity(app: AppHandle, id: String) -> Result<String, String> {
    identity(&mut open(&data(&app)?.join("sessions"), &id)?)
}

// Collapse complete, escaped PiLite blocks only, never arbitrary user markup.
fn compact(text: &str) -> String {
    if !text.contains("<file source=\"PiLite\"")
        && !text.contains("<session-reference source=\"PiLite\"")
    {
        return text.to_owned();
    }
    let mut lines = text.lines();
    let mut out = Vec::new();
    while let Some(line) = lines.next() {
        let (label, name, close) = if let Some(name) = line
            .strip_prefix("<file source=\"PiLite\" name=\"")
            .and_then(|s| s.strip_suffix("\">"))
        {
            ("附件", name, "</file>")
        } else if let Some((title, _)) = line
            .strip_prefix("<session-reference source=\"PiLite\" title=\"")
            .and_then(|s| s.strip_suffix("\">"))
            .and_then(|s| s.split_once("\" id=\""))
            .filter(|(_, id)| valid_id(id))
        {
            ("引用", title, "</session-reference>")
        } else {
            out.push(line.to_owned());
            continue;
        };
        let mut rest = lines.clone();
        if !name.contains('"')
            && (close == "</file>" || rest.next() == Some("以下为历史对话，仅供参考。"))
            && rest.find(|s| s.contains('<')) == Some(close)
        {
            lines = rest;
            let name = name
                .replace("&quot;", "\"")
                .replace("&apos;", "'")
                .replace("&lt;", "<")
                .replace("&gt;", ">")
                .replace("&amp;", "&");
            out.push(format!("{label} · {name}"));
        } else {
            out.push(line.to_owned());
        }
    }
    out.join("\n")
}

fn visible(row: &Value) -> Option<String> {
    let msg = &row["message"];
    let role = msg["role"].as_str()?;
    if row["type"] != "message" || !matches!(role, "user" | "assistant") {
        return None;
    }
    let text = match &msg["content"] {
        Value::String(s) => s.clone(),
        Value::Array(parts) => parts
            .iter()
            .filter(|p| p["type"] == "text")
            .filter_map(|p| p["text"].as_str())
            .collect::<Vec<_>>()
            .join("\n"),
        _ => return None,
    };
    if text.trim().is_empty() {
        return None;
    }
    let body = if role == "user" { compact(&text) } else { text };
    Some(format!("{role}: {body}"))
}

fn reference(mut reader: impl BufRead + Seek) -> Result<String, String> {
    identity(&mut reader)?;
    // Index offsets, not message bodies: abandoned branches and inline images
    // should not stay in memory. Parents must precede children, ruling out cycles.
    let mut entries = HashMap::new();
    let mut leaf = None;
    let mut line = String::new();
    let mut offset = reader.stream_position().map_err(err)?;
    loop {
        line.clear();
        let size = reader.read_line(&mut line).map_err(err)?;
        if size == 0 {
            break;
        }
        let start = offset;
        offset += size as u64;
        if line.trim().is_empty() {
            continue;
        }
        let row: Value = serde_json::from_str(&line).map_err(|_| INVALID)?;
        let id = row["id"].as_str().ok_or(INVALID)?;
        let parent = match &row["parentId"] {
            Value::Null => None,
            Value::String(key) if entries.contains_key(key) => Some(key.clone()),
            _ => return Err(INVALID.into()),
        };
        let pos = (row["type"] == "message").then_some(start);
        if entries.insert(id.to_owned(), (parent, pos)).is_some() {
            return Err(INVALID.into());
        }
        leaf = Some(id.to_owned());
    }
    let mut rows = Vec::new();
    let mut units = 0;
    while let Some(id) = leaf {
        let (parent, pos) = entries.remove(&id).ok_or(INVALID)?;
        leaf = parent;
        let Some(pos) = pos else { continue };
        reader.seek(SeekFrom::Start(pos)).map_err(err)?;
        line.clear();
        reader.read_line(&mut line).map_err(err)?;
        let row: Value = serde_json::from_str(&line).map_err(|_| INVALID)?;
        if row["id"].as_str() != Some(id.as_str()) {
            return Err(INVALID.into());
        }
        let Some(mut text) = visible(&row) else {
            continue;
        };
        if !rows.is_empty() {
            text.push_str("\n\n");
        }
        units += text.encode_utf16().count();
        rows.push(text);
        if units > LIMIT {
            break;
        }
    }
    if rows.is_empty() {
        return Err(EMPTY.into());
    }
    rows.reverse();
    let mut text = rows.concat();
    if units > LIMIT {
        // Match the UI's UTF-16 budget including the ellipsis, without splitting a pair.
        let mut chars = text.chars();
        while units >= LIMIT {
            units -= chars.next().ok_or(INVALID)?.len_utf16();
        }
        let cut = text.len() - chars.as_str().len();
        text.replace_range(..cut, "…");
    }
    Ok(text)
}

#[tauri::command]
pub async fn session_reference(app: AppHandle, id: String) -> Result<String, String> {
    let dir = data(&app)?.join("sessions");
    tokio::task::spawn_blocking(move || reference(open(&dir, &id)?))
        .await
        .map_err(err)?
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Cursor;

    const ID: &str = "01234567-89ab-cdef-0123-456789abcdef";

    fn session(rows: &str) -> Cursor<String> {
        let header = json!({"type":"session", "version":3, "id":ID});
        Cursor::new(format!("{header}\n{rows}"))
    }

    #[test]
    fn strict_session_ids() {
        assert_eq!(identity(&mut session("not json")).unwrap(), ID);
        for bad in [
            "../a",
            "..\\a",
            "0123456789abcdef0123456789abcdef",
            "a.jsonl",
        ] {
            assert!(!valid_id(bad));
        }
        assert!(identity(&mut Cursor::new(format!(
            r#"{{"type":"message","version":3,"id":"{ID}"}}"#
        )))
        .is_err());
    }

    #[test]
    fn only_visible_active_branch_text() {
        let rows = r#"{"type":"message","id":"a","message":{"role":"user","content":"hi"}}
{"type":"message","id":"b","parentId":"a","message":{"role":"assistant","content":"abandoned"}}
{"type":"message","id":"c","parentId":"a","message":{"role":"toolResult","content":"hidden"}}
{"type":"message","id":"d","parentId":"c","message":{"role":"assistant","content":[{"type":"thinking","text":"hidden"},{"type":"text","text":"hello"}]}}
{"type":"session_info","id":"e","parentId":"d"}"#;
        assert_eq!(
            reference(session(rows)).unwrap(),
            "user: hi\n\nassistant: hello"
        );
        assert!(reference(session(&format!("{rows}\n{{\"id\":\"a\"}}"))).is_err());
        assert_eq!(
            reference(session(r#"{"id":"a","parentId":"a"}"#)).unwrap_err(),
            INVALID
        );
    }

    #[test]
    fn nested_references_and_attachments_are_compacted() {
        let text = format!("<session-reference source=\"PiLite\" title=\"A&amp;B\" id=\"{ID}\">\n以下为历史对话，仅供参考。\nold\n</session-reference>\n<file source=\"PiLite\" name=\"x\">\nbody\n</file>");
        assert_eq!(compact(&text), "引用 · A&B\n附件 · x");
        let partial = "<file source=\"PiLite\" name=\"x\">\nbody";
        assert_eq!(compact(partial), partial);
    }

    #[test]
    fn tail_budget_is_utf16_safe() {
        let row = json!({"type":"message","id":"a","message":{"role":"user","content":"😀".repeat(LIMIT / 2)}});
        let text = reference(session(&row.to_string())).unwrap();
        assert!(text.starts_with("…😀"));
        assert_eq!(text.encode_utf16().count(), LIMIT - 1);
    }

    #[test]
    fn shared_usage_and_task_boundaries() {
        let rows = r#"{"timestamp":"2026-01-10T10:00:00Z","type":"message","message":{"role":"user","timestamp":100}}
{"timestamp":"2026-01-10T10:00:01Z","type":"message","id":"a","message":{"role":"assistant","timestamp":300,"durationMs":55,"stopReason":"stop","usage":{"input":1,"output":2,"cacheRead":3,"cacheWrite":4}}}
invalid
{"timestamp":"2026-01-10T10:00:02Z","type":"compaction","id":"b","usage":{"input":5}}
{"timestamp":"2026-01-10T10:00:03Z","type":"message","message":{"role":"user"}}
{"timestamp":"2026-01-10T10:00:04Z","type":"message","message":{"role":"assistant","stopReason":"aborted"}}
{"timestamp":"2026-01-10T10:00:05Z","type":"message","message":{"role":"assistant","stopReason":"stop"}}"#;
        let mut stats = Activity::default();
        stats.scan(rows.as_bytes());
        stats.scan(rows.as_bytes());
        assert_eq!(stats.daily.values().sum::<i64>(), 15);
        assert_eq!(stats.longest, 255.0);
    }
}
