//! Manage Agents::default(), register agent_rpc, agent_stop, runtime_task and
//! await shutdown(app) on RunEvent::Exit (before the async runtime goes away).
use serde_json::{json, Value};
use std::{
    collections::HashMap,
    env, fs,
    path::{Path, PathBuf},
    process::Stdio,
    sync::Arc,
    time::Duration,
};
use tauri::{AppHandle, Emitter, Listener, Manager, State};
use tokio::{
    io::{AsyncBufReadExt, AsyncReadExt, AsyncWriteExt, BufReader},
    process::{Child, ChildStdin, Command},
    sync::{oneshot, Mutex},
    task::JoinHandle,
    time::timeout,
};
use uuid::Uuid;

type Result<T> = std::result::Result<T, String>;
fn err(e: impl std::fmt::Display) -> String {
    e.to_string()
}
fn array(v: &Value) -> &[Value] {
    v.as_array().map(Vec::as_slice).unwrap_or_default()
}
fn valid_id(id: &str) -> bool {
    !id.is_empty()
        && id.len() <= 128
        && id
            .bytes()
            .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'-' | b'_'))
}
fn directory(path: PathBuf) -> Result<PathBuf> {
    fs::create_dir_all(&path).map_err(err)?;
    Ok(path)
}
fn data(app: &AppHandle) -> Result<PathBuf> {
    directory(app.path().app_data_dir().map_err(err)?)
}

fn runtime_dir(app: &AppHandle, _resource: &str) -> Result<PathBuf> {
    let runtime = app.path().resource_dir().map_err(err)?.join("runtime");
    #[cfg(debug_assertions)]
    if !runtime.join(_resource).is_file() {
        return Ok(Path::new(env!("CARGO_MANIFEST_DIR")).join("../agent"));
    }
    Ok(runtime)
}

// Only the provider selects a bundled file. Model IDs may themselves contain
// slashes; use them solely as catalog keys, never as paths.
#[tauri::command]
pub fn bundled_model_name(app: AppHandle, model: String) -> Option<String> {
    let runtime = runtime_dir(&app, "session.mjs").ok()?;
    catalog_name(&runtime, &model)
}

fn catalog_name(runtime: &Path, model: &str) -> Option<String> {
    let (provider, id) = model.split_once('/')?;
    if !valid_id(provider) || id.is_empty() {
        return None;
    }
    let path = runtime
        .join("node_modules/@earendil-works/pi-ai/dist/providers/data")
        .join(format!("{provider}.json"));
    if !path.symlink_metadata().ok()?.is_file() {
        return None;
    }
    let catalog: Value = serde_json::from_slice(&fs::read(path).ok()?).ok()?;
    let key = format!("chat:{id}");
    let row = catalog
        .as_object()?
        .values()
        .find_map(|group| group.get(&key))?;
    // Provider IDs are case-sensitive even on case-insensitive file systems.
    if row["provider"] != provider {
        return None;
    }
    let name = row["name"].as_str()?.trim();
    (!name.is_empty()).then(|| name.to_owned())
}

#[test]
fn preview_uses_only_the_matching_chat_name_from_bundled_data() {
    let root = tempfile::tempdir().unwrap();
    let data = root
        .path()
        .join("node_modules/@earendil-works/pi-ai/dist/providers/data");
    fs::create_dir_all(&data).unwrap();
    fs::write(
        data.join("qa-provider.json"),
        br#"{"api": {
            "chat:org/name": {"provider":"qa-provider", "name":"Display Name"},
            "image:only": {"provider":"qa-provider", "name":"Image"}
        }}"#,
    )
    .unwrap();
    let lookup = |id| catalog_name(root.path(), id);
    assert_eq!(lookup("qa-provider/org/name").as_deref(), Some("Display Name"));
    for key in [
        "qa-provider/only",
        "QA-provider/org/name",
        "other/org/name",
        "qa-provider/",
        "../org/name",
        "..\\qa-provider/org/name",
    ] {
        assert_eq!(lookup(key), None);
    }
}

// Never search for an executable or a script relative to the project. In dev
// resolve PATH before changing cwd; release builds require our bundled Node.
fn node(app: &AppHandle, script: &'static str) -> Result<Command> {
    let resource = match script {
        "skills" | "registry" => "plugins.mjs",
        _ => script,
    };
    let runtime = runtime_dir(app, resource)?;
    let name = if cfg!(windows) { "node.exe" } else { "node" };
    let exe = runtime.join(name);
    #[cfg(debug_assertions)]
    let exe = if exe.is_file() {
        exe
    } else {
        env::split_paths(&env::var_os("PATH").unwrap_or_default())
            .filter(|p| p.is_absolute())
            .map(|p| p.join(name))
            .find(|p| p.is_file())
            .ok_or("Install Node.js 24 or prepare the PiLite runtime")?
    };
    if !exe.is_file() || !runtime.join(resource).is_file() {
        return Err("Missing PiLite runtime".into());
    }
    let mut cmd = Command::new(exe);
    cmd.current_dir(&runtime)
        .kill_on_drop(true)
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped());
    #[cfg(windows)]
    cmd.creation_flags(0x08000000); // CREATE_NO_WINDOW
    #[cfg(unix)]
    cmd.process_group(0);
    for (key, _) in env::vars_os() {
        if key
            .to_string_lossy()
            .to_ascii_uppercase()
            .starts_with("PILITE_")
        {
            cmd.env_remove(key);
        }
    }
    cmd.env_remove("NODE_OPTIONS")
        .env_remove("NODE_PATH")
        .env("PILITE_CATALOG", data(app)?.join("catalog.json"));
    if script == "session.mjs" {
        cmd.arg("--optimize-for-size");
    }
    match script {
        "skills" => {
            cmd.args(["--input-type=module", "-e", SKILLS, "--"]);
        }
        "registry" => {
            cmd.args(["--input-type=module", "-e", REGISTRY, "--"]);
        }
        _ => {
            cmd.arg(runtime.join(script));
        }
    }
    Ok(cmd)
}

// Windows uses either one proxy for every protocol or a list like
// "http=host:8080;https=host:8443". Releases and all their assets use HTTPS.
#[cfg(windows)]
fn https_proxy_server(server: &str) -> Option<String> {
    let address = if server.contains('=') {
        server.split(';').find_map(|item| {
            let (scheme, address) = item.split_once('=')?;
            scheme.trim().eq_ignore_ascii_case("https").then_some(address)
        })?
    } else {
        server
    };
    let address = address.trim();
    let url = if address.contains("://") {
        tauri::Url::parse(address).ok()?
    } else {
        tauri::Url::parse(&format!("http://{address}")).ok()?
    };
    if !matches!(url.scheme(), "http" | "https") || !url.has_host() || url.port() == Some(0)
        || !url.username().is_empty() || url.password().is_some() || url.path() != "/"
        || url.query().is_some() || url.fragment().is_some()
    {
        return None;
    }
    Some(url.to_string())
}

#[cfg(windows)]
fn windows_update_proxy() -> Option<(String, String)> {
    use winreg::{enums::HKEY_CURRENT_USER, RegKey};
    if env::var_os("HTTPS_PROXY").is_some() || env::var_os("HTTP_PROXY").is_some() {
        return None;
    }
    let key = RegKey::predef(HKEY_CURRENT_USER)
        .open_subkey(r"Software\Microsoft\Windows\CurrentVersion\Internet Settings").ok()?;
    if key.get_value::<u32, _>("ProxyEnable").ok()? == 0 {
        return None;
    }
    let server: String = key.get_value("ProxyServer").ok()?;
    let bypass: String = key.get_value("ProxyOverride").unwrap_or_default();
    let no_proxy = env::var("NO_PROXY").unwrap_or_default();
    Some((https_proxy_server(&server)?, format!("{no_proxy},{}", bypass.replace(';', ","))))
}

pub fn release_command(app: &AppHandle) -> Result<Command> {
    let mut cmd = node(app, "release.mjs")?;
    let settings = crate::read_settings(app.clone())?;
    proxy(&mut cmd, &settings);
    // NODE_USE_ENV_PROXY alone does not read Windows Internet Settings.
    #[cfg(windows)]
    if settings["systemProxy"] != false && settings["proxyUrl"].as_str().unwrap_or("").is_empty() {
        if let Some((url, bypass)) = windows_update_proxy() {
            cmd.env("HTTPS_PROXY", url).env("NO_PROXY", bypass);
        }
    }
    // Never inherit a shell's development-only TLS bypass for installers.
    cmd.env_remove("NODE_TLS_REJECT_UNAUTHORIZED")
        .arg(env!("CARGO_PKG_VERSION"));
    Ok(cmd)
}

#[cfg(all(windows, test))]
#[test]
fn update_proxy_uses_the_https_route_and_rejects_unsafe_values() {
    assert_eq!(https_proxy_server("127.0.0.1:7890").as_deref(), Some("http://127.0.0.1:7890/"));
    assert_eq!(
        https_proxy_server("http=other:8080; HTTPS=https://proxy:8443; socks=localhost:1080").as_deref(),
        Some("https://proxy:8443/")
    );
    for invalid in ["", "http=other:8080", "socks5://localhost:1080", "user:pw@proxy:8080", "proxy:0", "proxy:8080/path"] {
        assert!(https_proxy_server(invalid).is_none());
    }
}

fn providers(cmd: &mut Command, settings: &Value) {
    let mut providers = Vec::new();
    for (index, p) in array(&settings["providers"]).iter().enumerate() {
        // Do not let a provider supply the name of an arbitrary environment variable.
        let mut key = String::new();
        if let Some(secret) = p["apiKey"].as_str().filter(|s| !s.is_empty()) {
            key = format!("PILITE_API_KEY_{index}");
            cmd.env(&key, secret);
        }
        let headers = p["headers"].as_object().map(|_| p["headers"].to_string());
        providers.push(json!({"id":p["id"], "name":p["name"], "api":p["api"],
            "baseUrl":p["endpoint"], "models":p["models"], "key":key, "headers":headers}));
    }
    cmd.env("PILITE_PROVIDER", Value::Array(providers).to_string())
        .env(
            "PILITE_IMPORT_PI",
            if settings["importPi"] == true {
                "1"
            } else {
                "0"
            },
        );
    if settings["windows"].is_object() {
        cmd.env("PILITE_WINDOWS", settings["windows"].to_string());
    }
    proxy(cmd, settings);
}
fn proxy(cmd: &mut Command, settings: &Value) {
    // Match the UI default, including before the first settings save.
    if settings["systemProxy"] != false {
        cmd.env("NODE_USE_ENV_PROXY", "1");
        if let Some(url) = settings["proxyUrl"].as_str().filter(|s| !s.is_empty()) {
            #[cfg(target_os = "macos")]
            cmd.env_remove("http_proxy").env_remove("https_proxy").env_remove("no_proxy");
            cmd.env("HTTPS_PROXY", url)
                .env("HTTP_PROXY", url)
                .env("PILITE_PROXY", url)
                .env(
                    "NO_PROXY",
                    format!(
                        "localhost,127.0.0.1,::1,{}",
                        env::var("NO_PROXY").unwrap_or_default()
                    ),
                );
        } else {
            #[cfg(target_os = "macos")]
            crate::mac_proxy::apply(cmd);
        }
    }
}

fn tools(cmd: &mut Command, settings: &Value, root: &str) {
    let mut tools = Vec::new();
    for name in array(&settings["tools"])
        .iter()
        .chain(array(&settings["webTools"]))
        .filter_map(Value::as_str)
    {
        let name = match name {
            "bash" if cfg!(windows) && settings["usePowerShell"] == true => "powershell",
            "read" | "edit" | "write" | "grep" | "find" | "ls" | "bash" | "web_search"
            | "web_fetch" => name,
            _ => continue,
        };
        if !tools.contains(&name) {
            tools.push(name);
        }
    }
    if tools.is_empty() {
        cmd.arg("--no-tools");
    } else {
        cmd.arg("--tools").arg(tools.join(","));
    }
    if settings["cacheMiss"] == true {
        cmd.arg("--cache-miss");
    }
    let agents = &settings["subagents"];
    let config = agents["projects"]
        .get(root.to_uppercase())
        .unwrap_or(&agents["global"]);
    if config["enabled"] == true {
        let roles: Vec<_> = array(&config["roles"]).iter().filter(|r| r["enabled"] == true).map(|r| json!({
            "Id":r["id"], "Name":r["name"], "Enabled":true, "Description":r["description"],
            "Prompt":r["prompt"], "Tools":r["tools"], "Model":r["model"], "Effort":r["effort"]
        })).collect();
        let disabled: Vec<_> = array(&settings["disabled"])
            .iter()
            .filter(|id| roles.iter().any(|r| r["Model"] == **id))
            .collect();
        cmd.env(
            "PILITE_SUBAGENTS",
            json!({"Enabled":true,"Limit":config["limit"],
            "DisabledModels":disabled,"Roles":roles})
            .to_string(),
        );
    }
}

// Only activate resources returned by plugins.mjs, not extension paths from IPC.
fn plugin_dir(base: &Path, key: &str) -> Result<PathBuf> {
    if key.len() != 32 || !key.bytes().all(|b| b.is_ascii_hexdigit()) {
        return Err("Invalid plugin ID".into());
    }
    Ok(base.join("plugins").join(key))
}
fn plugin_index(base: &Path, id: &str, settings: &Value) -> Result<Option<PathBuf>> {
    let mut list = Vec::new();
    for p in array(&settings["plugins"]) {
        let key = p["Id"].as_str().ok_or("Missing plugin ID")?;
        let file = plugin_dir(base, key)?.join("manifest.json");
        let mut plugin: Value =
            serde_json::from_slice(&fs::read(file).map_err(err)?).map_err(err)?;
        for field in ["Enabled", "Project"] {
            plugin[field] = p[field].clone();
        }
        list.push(plugin);
    }
    if !list.is_empty() {
        let dir = directory(base.join("plugins"))?;
        let index = dir.join(format!("active-{id}.json"));
        fs::write(&index, Value::Array(list).to_string()).map_err(err)?;
        return Ok(Some(index));
    }
    Ok(None)
}

// Fixed modules only. All user input follows `--`, never interpolated into JS.
// Discover with the same project trust, package rules and YAML parser as Pi.
const SKILLS: &str = r#"
import {readFileSync,statSync} from 'node:fs'
import {getAgentDir} from './node_modules/@earendil-works/pi-coding-agent/dist/config.js'
import {SettingsManager} from './node_modules/@earendil-works/pi-coding-agent/dist/core/settings-manager.js'
import {ProjectTrustStore,hasTrustRequiringProjectResources} from './node_modules/@earendil-works/pi-coding-agent/dist/core/trust-manager.js'
import {DefaultPackageManager} from './node_modules/@earendil-works/pi-coding-agent/dist/core/package-manager.js'
import {loadSkills} from './node_modules/@earendil-works/pi-coding-agent/dist/core/skills.js'
import {activePlugins} from './plugins.mjs'
const [root,mode,...added]=process.argv.slice(1),agentDir=getAgentDir(),cwd=root||agentDir
const settingsManager=SettingsManager.create(cwd,agentDir,{projectTrusted:false})
if(root) settingsManager.setProjectTrusted(new ProjectTrustStore(agentDir).get(cwd) ??
  (!hasTrustRequiringProjectResources(cwd)||settingsManager.getDefaultProjectTrust()==='always'))
const {skills}=await new DefaultPackageManager({cwd,agentDir,settingsManager}).resolve()
for(const p of activePlugins(process.env.PILITE_PLUGIN_FILE,root))
  for(const path of p.Skills) skills.push({path,enabled:true,metadata:{scope:p.Project?'project':'user'}})
const found=[],seen=new Set()
let remaining=4*1024*1024
for(const item of [...skills,...added.map(path=>({path,enabled:true}))]) {
  if(!item.enabled) continue
  for(const s of loadSkills({cwd,agentDir,skillPaths:[item.path],includeDefaults:false}).skills) {
    if(seen.has(s.name)) continue
    seen.add(s.name)
    const file=s.filePath, scope=item.metadata?.scope==='project'?'项目':'全局'
    let body=''
    if(mode==='preview') try {
      const size=statSync(file).size
      if(size<=remaining) {
        remaining-=size
        body=readFileSync(file,'utf8').replace(/^\uFEFF/,'').replace(/\r\n/g,'\n').replace(/^---\n[\s\S]*?\n---(?:\n|$)/,'').trim()
      }
    } catch {}
    found.push({name:s.name,description:s.description,file,scope,body})
  }
}
process.stdout.write(JSON.stringify(found))
"#;

// The webview's connect-src intentionally excludes external sites.
const REGISTRY: &str = r#"
const path=process.argv[1]
if(!/^(-\/v1\/search\?[^#]*|(?:%40[\w.-]+%2F)?[\w.-]+\/latest)$/.test(path)) throw Error()
const response=await fetch('https://registry.npmjs.org/'+path,{redirect:'error',signal:AbortSignal.timeout(15000)})
if(!response.ok) throw Error()
let size=0
for await(const chunk of response.body) {
  if((size+=chunk.length)>8388608) throw Error()
  process.stdout.write(chunk)
}
"#;

fn added(settings: &Value) -> impl Iterator<Item = &str> {
    array(&settings["skills"]["added"])
        .iter()
        .filter_map(Value::as_str)
        .filter(|file| {
            let path = Path::new(file);
            path.is_absolute() && file.ends_with(".md") && path.is_file()
        })
}
async fn discover(
    app: &AppHandle,
    root: &str,
    settings: &Value,
    index: Option<&Path>,
    preview: bool,
) -> Result<String> {
    let mut cmd = node(app, "skills")?;
    if let Some(file) = index {
        cmd.env("PILITE_PLUGIN_FILE", file);
    }
    cmd.env("PI_OFFLINE", "1")
        .arg(root)
        .arg(if preview { "preview" } else { "session" })
        .args(added(settings));
    let output = timeout(Duration::from_secs(15), cmd.output())
        .await
        .map_err(err)?
        .map_err(err)?;
    if !output.status.success() {
        return Err("无法读取 Pi 技能，请检查 Pi 配置。".into());
    }
    String::from_utf8(output.stdout).map_err(err)
}

fn approval(settings: &Value) -> &'static str {
    match settings["approval"].as_str() {
        Some("full") => "full",
        Some("auto") => "auto",
        _ => "ask",
    }
}
async fn session(
    app: &AppHandle,
    id: &str,
    root: &str,
    settings: &Value,
) -> Result<(Child, fs::File)> {
    let cwd = if root.is_empty() {
        crate::session_dir(app, id)?
    } else {
        crate::checked_root(root)?
    };
    let base = data(app)?;
    let chat = crate::storage::root(app)?;
    let dir = crate::storage::directory(chat.join("sessions"), false)?;
    let (temp, lease) = crate::cache::tool_temp(&chat)?;
    // SessionManager.open preserves an explicit path even on the first prompt.
    // Keep transcripts outside the workspace, and never accept a path via IPC.
    let file = dir.join(format!("pi-{id}.jsonl"));
    if file.is_symlink() {
        return Err("Invalid session file".into());
    }
    let mut cmd = node(app, "session.mjs")?;
    cmd.current_dir(&cwd)
        .stdin(Stdio::piped())
        .arg("--no-extensions")
        .arg("--session")
        .arg(file)
        .env("PI_CODING_AGENT_SESSION_DIR", dir)
        .env("TEMP", &temp)
        .env("TMP", &temp)
        .env("TMPDIR", &temp)
        .env("PILITE_APPROVAL", approval(settings));
    providers(&mut cmd, settings);
    tools(&mut cmd, settings, root);
    let index = plugin_index(&base, id, settings)?;
    if let Some(file) = &index {
        cmd.env("PILITE_PLUGIN_FILE", file);
    }
    let disabled = array(&settings["skills"]["disabled"]);
    if disabled.is_empty() {
        for file in added(settings) {
            cmd.arg("--skill").arg(file);
        }
    } else {
        // --no-skills suppresses ALL defaults and plugin skills. Re-add every enabled file.
        cmd.arg("--no-skills");
        let output = discover(
            app,
            &cwd.to_string_lossy(),
            settings,
            index.as_deref(),
            false,
        )
        .await?;
        let skills: Vec<Value> = serde_json::from_str(&output).map_err(err)?;
        for file in skills.iter().filter_map(|s| s["file"].as_str()) {
            if !disabled
                .iter()
                .filter_map(Value::as_str)
                .any(|d| d.to_lowercase() == file.to_lowercase())
            {
                cmd.arg("--skill").arg(file);
            }
        }
    }
    Ok((cmd.spawn().map_err(err)?, lease))
}

async fn terminate(child: &mut Child) {
    if let Some(pid) = child.id() {
        #[cfg(unix)]
        {
            use nix::{sys::signal, unistd::Pid};
            // node() creates a private process group. Signal it directly rather
            // than spawning /bin/kill on every chat switch. Never signal group 0.
            if let Ok(group @ 1..) = i32::try_from(pid) {
                let _ = signal::killpg(Pid::from_raw(group), signal::SIGKILL);
            }
        }
        #[cfg(windows)]
        {
            let mut cmd = Command::new(
                PathBuf::from(env::var_os("SystemRoot").unwrap_or_else(|| "C:\\Windows".into()))
                    .join("System32/taskkill.exe"),
            );
            cmd.creation_flags(0x08000000)
                .args(["/T", "/F", "/PID"])
                .arg(pid.to_string());
            let _ = timeout(
                Duration::from_secs(2),
                cmd.kill_on_drop(true)
                    .stdout(Stdio::null())
                    .stderr(Stdio::null())
                    .status(),
            )
            .await;
        }
    }
    let _ = child.kill().await;
}

struct Agent {
    root: String,
    mode: &'static str,
    approval_event: Value,
    input: ChildStdin,
    cancel: oneshot::Sender<()>,
    monitor: JoinHandle<()>,
}
impl Agent {
    async fn stop(self) {
        let _ = self.cancel.send(());
        let _ = self.monitor.await;
    }
}

// The caller holds only this session's lock. No prompt or extension dialog
// blocks stdout processing; responses, including failures, go to the UI verbatim.
async fn start(app: AppHandle, id: &str, root: &str, settings: &Value) -> Result<Agent> {
    let (mut child, lease) = session(&app, id, root, settings).await?;
    let input = child.stdin.take().unwrap();
    let mut lines = BufReader::new(child.stdout.take().unwrap()).lines();
    let mut stderr = child.stderr.take().unwrap();
    let (cancel, cancelled) = oneshot::channel();
    let (ready, started) = oneshot::channel();
    let event = format!("pi:{id}");
    let monitor = tokio::spawn(async move {
        // Drain stderr independently; Node warnings are not protocol errors.
        let drain = tokio::spawn(async move {
            let _ = tokio::io::copy(&mut stderr, &mut tokio::io::sink()).await;
        });
        let pump = async {
            let mut ready = Some(ready);
            while let Some(line) = lines.next_line().await.map_err(err)? {
                if line.trim().is_empty() {
                    continue;
                }
                let packet: Value = serde_json::from_str(&line).map_err(err)?;
                drop(line);
                let Some(packet) = crate::chat_events::for_webview(packet) else {
                    continue;
                };
                app.emit(&event, &packet).map_err(err)?;
                if packet["type"] == "extension_ui_request"
                    && packet["method"] == "setStatus"
                    && packet["statusKey"] == "pilite-approval"
                {
                    if packet["statusText"] != "ready" {
                        return Err("Pi tool approval unavailable".to_owned());
                    }
                    if let Some(tx) = ready.take() {
                        app.emit(&event, json!({"type":"ready"})).map_err(err)?;
                        let _ = tx.send(packet);
                    }
                }
            }
            Err("Pi RPC disconnected".to_owned())
        };
        let result: Result<()> = tokio::select! {
            _ = cancelled => Ok(()),
            result = pump => result,
        };
        terminate(&mut child).await;
        drop(lease);
        drain.abort();
        if let Err(message) = result {
            let _ = app.emit(&event, json!({"type":"process_error", "message":message}));
        }
        let _ = app.emit(&event, json!({"type":"process_exit"}));
    });
    // Fail closed: Pi can skip a broken extension without failing process startup.
    match timeout(Duration::from_secs(20), started).await {
        Ok(Ok(approval_event)) => Ok(Agent {
            root: root.into(),
            mode: approval(settings),
            approval_event,
            input,
            cancel,
            monitor,
        }),
        result => {
            let _ = cancel.send(());
            let _ = monitor.await;
            Err(if result.is_err() {
                "Pi tool approval startup timed out"
            } else {
                "Pi failed to start"
            }
            .into())
        }
    }
}

type Slot = Arc<Mutex<Option<Agent>>>;
#[derive(Default)]
pub struct Agents(Mutex<HashMap<String, Slot>>);

#[tauri::command]
pub async fn agent_rpc(
    app: AppHandle,
    agents: State<'_, Agents>,
    id: String,
    root: String,
    command: Value,
    settings: Value,
) -> Result<()> {
    if !valid_id(&id) {
        return Err("Invalid session ID".into());
    }
    // In particular, direct `bash`, `switch_session`, and `export_html` bypass
    // the approval extension or permit arbitrary file paths.
    let kind = command["type"].as_str().ok_or("Missing RPC command")?;
    if !matches!(
        kind,
        "get_state"
            | "get_entries"
            | "get_messages"
            | "get_tree"
            | "get_commands"
            | "get_available_models"
            | "get_available_thinking_levels"
            | "get_session_stats"
            | "get_last_assistant_text"
            | "get_fork_messages"
            | "set_session_name"
            | "clone"
            | "set_model"
            | "cycle_model"
            | "set_thinking_level"
            | "cycle_thinking_level"
            | "set_auto_compaction"
            | "set_auto_retry"
            | "set_steering_mode"
            | "set_follow_up_mode"
            | "prompt"
            | "steer"
            | "follow_up"
            | "abort"
            | "clear_queue"
            | "abort_retry"
            | "compact"
            | "extension_ui_response"
    ) {
        return Err("Unsupported Pi RPC command".into());
    }
    let slot = agents.0.lock().await.entry(id.clone()).or_default().clone();
    let mut active = slot.lock().await;
    if active.as_ref().is_some_and(|p| p.monitor.is_finished()) {
        *active = None;
    }
    if let Some(p) = active.as_ref() {
        if p.root != root || p.mode != approval(&settings) {
            return Err("Stop the agent before changing project or permissions".into());
        }
        // A remounted chat controller needs the extension's original readiness signal.
        if kind == "get_state" {
            app.emit(&format!("pi:{id}"), &p.approval_event)
                .map_err(err)?;
        }
    } else {
        if kind == "extension_ui_response" {
            return Err("Pi request expired".into());
        }
        match start(app.clone(), &id, &root, &settings).await {
            Ok(p) => *active = Some(p),
            Err(message) => {
                let _ = app.emit(
                    &format!("pi:{id}"),
                    json!({"type":"process_error","message":message}),
                );
                return Err(message);
            }
        }
    }
    let mut line = serde_json::to_vec(&command).map_err(err)?;
    line.push(b'\n');
    let input = &mut active.as_mut().unwrap().input;
    let write = timeout(Duration::from_secs(10), input.write_all(&line))
        .await
        .map_err(err)
        .and_then(|r| r.map_err(err));
    if write.is_err() {
        active.take().unwrap().stop().await;
    }
    write
}

#[tauri::command]
pub async fn agent_stop(agents: State<'_, Agents>, id: String) -> Result<()> {
    let slot = agents.0.lock().await.get(&id).cloned();
    if let Some(slot) = slot {
        let mut active = slot.lock().await;
        if let Some(p) = active.take() {
            p.stop().await;
        }
        let mut map = agents.0.lock().await;
        if Arc::strong_count(&slot) == 2 {
            map.remove(&id);
        }
    }
    Ok(())
}

pub async fn shutdown(app: &AppHandle) {
    let agents = app.state::<Agents>();
    let slots = std::mem::take(&mut *agents.0.lock().await);
    let mut jobs = Vec::new();
    for slot in slots.into_values() {
        jobs.push(tokio::spawn(async move {
            if let Some(p) = slot.lock().await.take() {
                p.stop().await;
            }
        }));
    }
    for job in jobs {
        let _ = job.await;
    }
}

async fn login(app: &AppHandle, provider: &str, options: &Value, token: &str) -> Result<String> {
    if !matches!(
        provider,
        "openai" | "anthropic" | "github-copilot" | "kimi-coding"
    ) {
        return Err("Invalid provider".into());
    }
    if !valid_id(token) {
        return Err("Invalid login token".into());
    }
    let steps = format!("pilite-step-{token}");
    let mut cmd = node(app, "login.mjs")?;
    proxy(&mut cmd, options);
    let mut child = cmd
        .env("PI_OAUTH_CALLBACK_HOST", "127.0.0.1")
        .arg(provider)
        .stdin(Stdio::piped())
        .stderr(Stdio::null())
        .spawn()
        .map_err(err)?;
    let mut input = child.stdin.take().unwrap();
    let mut lines = BufReader::new(child.stdout.take().unwrap()).lines();
    let (tx, mut rx) = tokio::sync::mpsc::channel(4);
    let event = format!("pilite-login-{}", Uuid::new_v4());
    let listener = app.listen(event.clone(), move |e| {
        if let Ok(code) = serde_json::from_str::<String>(e.payload()) {
            let _ = tx.try_send(code);
        }
    });
    let result = timeout(Duration::from_secs(310),async {
        app.emit(&steps,json!({"type":"ready","event":event})).map_err(err)?;
        loop {
            tokio::select! {
                Some(code) = rx.recv() => {
                    if code.is_empty() { return Err("Login cancelled".to_string()); }
                    if code.len() > 8192 || code.contains(['\r','\n']) { return Err("Invalid code".to_string()); }
                    input.write_all(format!("{code}\n").as_bytes()).await.map_err(err)?;
                }
                line = lines.next_line() => {
                    let Some(line) = line.map_err(err)? else { break; };
                    app.emit(&steps,serde_json::from_str::<Value>(&line).map_err(err)?).map_err(err)?;
                }
            }
        }
        if !child.wait().await.map_err(err)?.success() { return Err("Login failed".to_string()); }
        Ok(String::new())
    }).await;
    app.unlisten(listener);
    result.map_err(err)?
}

// Preview only public pages, using the saved proxy settings. Do not start
// an Agent or pass its credentials, workspace or conversation to the helper.
#[tauri::command]
pub async fn link_preview(app: AppHandle, url: String) -> Result<Value> {
    static SLOTS: tokio::sync::Semaphore = tokio::sync::Semaphore::const_new(3);
    let _permit = SLOTS.try_acquire().map_err(err)?;
    let url = url.split('#').next().unwrap_or_default();
    if url.len() > 4096
        || url.contains('?')
        || !["https://", "http://"].iter().any(|p| url.starts_with(p))
    {
        return Err("Invalid preview URL".into());
    }
    let mut cmd = node(&app, "link-preview.mjs")?;
    proxy(&mut cmd, &crate::read_settings(app.clone())?);
    let output = timeout(Duration::from_secs(9), cmd.arg(url).output())
        .await
        .map_err(err)?
        .map_err(err)?;
    if !output.status.success() {
        return Err("Preview unavailable".into());
    }
    serde_json::from_slice(&output.stdout).map_err(err)
}

#[tauri::command]
pub async fn runtime_task(
    app: AppHandle,
    name: String,
    args: Vec<String>,
    input: Option<String>,
    options: Option<Value>,
) -> Result<String> {
    let options = options.unwrap_or(Value::Null);
    match (name.as_str(), args.len()) {
        ("login", 2) => return login(&app, &args[0], &options, &args[1]).await,
        ("plugin_status", 1) => {
            let path = plugin_dir(&data(&app)?, &args[0])?.join("status.json");
            return fs::read_to_string(path).map_err(err);
        }
        ("skills", 1) => {
            if !args[0].is_empty() {
                crate::checked_root(&args[0])?;
            }
            let index = plugin_index(&data(&app)?, &Uuid::new_v4().to_string(), &options)?;
            let result = discover(&app, &args[0], &options, index.as_deref(), true).await;
            if let Some(file) = index {
                let _ = fs::remove_file(file);
            }
            return result;
        }
        _ => {}
    }
    let script = match (name.as_str(), args.len()) {
        ("registry", 1) => "registry",
        ("catalog" | "catalog.mjs", 1) => "catalog.mjs",
        ("usage" | "usage.mjs", 2) => "usage.mjs",
        ("plugins" | "plugins.mjs", 1) if input.is_none() => "plugins.mjs",
        _ => return Err("Unsupported Pi task or arguments".into()),
    };
    let mut cmd = node(&app, script)?;
    proxy(&mut cmd, &options);
    let mut install = None;
    if script == "plugins.mjs" {
        let id = Uuid::new_v4().simple().to_string();
        let slot = directory(data(&app)?.join("plugins").join(&id))?;
        cmd.current_dir(&slot);
        install = Some((slot, id));
    } else if script == "catalog.mjs" {
        let query: Value = serde_json::from_str(&args[0]).map_err(err)?;
        if query[3].as_str().unwrap_or_default().is_empty() {
            cmd.env("PI_OFFLINE", "1");
        }
        if let Some(key) = input {
            cmd.env("PILITE_SYNC_KEY", key);
        }
    } else if let Some(key) = input {
        cmd.env("PILITE_USAGE_KEY", key);
    }
    let mut child = cmd.args(args).spawn().map_err(err)?;
    let mut stdout = child.stdout.take().unwrap();
    let mut stderr = child.stderr.take().unwrap();
    let mut out = Vec::new();
    let mut errors = Vec::new();
    let seconds = if install.is_some() { 180 } else { 20 };
    let result = timeout(Duration::from_secs(seconds), async {
        tokio::try_join!(
            child.wait(),
            stdout.read_to_end(&mut out),
            stderr.read_to_end(&mut errors)
        )
    })
    .await;
    let status = match result {
        Ok(Ok((status, _, _))) => status,
        _ => {
            terminate(&mut child).await;
            if let Some((slot, _)) = &install {
                let _ = fs::remove_dir_all(slot);
            }
            return Err(format!("Pi task {script} timed out or disconnected"));
        }
    };
    if !status.success() {
        if let Some((slot, _)) = &install {
            let _ = fs::remove_dir_all(slot);
        }
        if install.is_some() && !errors.is_empty() {
            return Err(String::from_utf8_lossy(&errors)
                .chars()
                .take(1024)
                .collect());
        }
        return Err(format!("Pi task {script} failed ({status})"));
    }
    if let Some((slot, id)) = install {
        let mut plugin: Value = serde_json::from_slice(&out).map_err(err)?;
        plugin["Id"] = Value::String(id);
        let manifest = plugin.to_string();
        fs::write(slot.join("manifest.json"), &manifest).map_err(err)?;
        return Ok(manifest);
    }
    String::from_utf8(out).map_err(err)
}
