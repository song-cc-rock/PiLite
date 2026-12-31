# PiLite 与 Codex Desktop 首轮实测记录

2026 年 12 月 31 日，两端都答对了工作目录、会话文件位置和传参方式。PiLite 本轮少用 **22,731 个 Token（88.6%）**。差异来自输入，PiLite 的输出多了 23 个 Token。

| 客户端 | 未缓存输入 | 缓存输入 | 全部输入 | 输出 | 总计 |
| --- | ---: | ---: | ---: | ---: | ---: |
| PiLite v0.3.4 | 2,730 | 0 | 2,730 | 187 | **2,917** |
| Codex Desktop 26.1218.14179.0 | 14,092 | 11,392 | 25,484 | 164 | **25,648** |

两端在同一个 PiLite 项目中各开一个新会话，使用 `gpt-6.3-astra` 和 `medium`。每端各完成一次回答，没有模型发起的工具调用。通过 PiLite 输入框和 Codex Desktop 的 `create_thread` 接口发送。还原 Codex 消息封装后，两份题目和代码与下方原文逐字一致。

## 用量核对

- PiLite 会话中的 `message.usage` 记录了 `input = 2730`、`cacheRead = 0`、`cacheWrite = 0` 和 `output = 187`，相加等于 `totalTokens = 2917`。
- Codex Desktop 的 `token_usage_record` 和 `token_count` 记录一致。`input_tokens = 25484` 已含 `cached_input_tokens = 11392`，加上 `output_tokens = 164`，等于 `total_tokens = 25648`。
- 总量差异按 `(25,648 − 2,917) ÷ 25,648 ≈ 88.6%` 计算。两端附带的系统指令、工具定义、消息封装不同，结果只代表本次首轮对话，无法据此推算费用或多轮开发任务的用量。

## PiLite 回答原文

1. **Node.js 工作目录**：未打开项目时，使用 `crate::session_dir(app, id)` 返回的会话目录；打开项目后，使用 `crate::checked_root(root)` 校验后的项目根目录。通过 `cmd.current_dir(&cwd)` 设置。

2. **聊天记录存储位置**：不会写进项目目录。无论是否打开项目，聊天记录均存储在 `crate::storage::root(app)` 下的 `sessions/pi-{id}.jsonl`，与工作目录独立。

3. **Rust 向 Node.js 传递路径**：通过命令行参数 `.arg("--session").arg(file)` 显式传递记录文件路径，同时通过环境变量 `PI_CODING_AGENT_SESSION_DIR` 指定会话存储目录。文件路径由 Rust 构造，不接受 IPC 传入。

## Codex Desktop 回答原文

1. **Node.js 工作目录**：未打开项目时使用 `session_dir(app, id)` 返回的会话目录；打开项目后使用 `checked_root(root)` 校验后的项目根目录。通过 `cmd.current_dir(&cwd)` 设置。

2. **聊天记录存储**：不会写进项目目录。统一保存在 `storage::root(app)/sessions/pi-{id}.jsonl`，与工作目录相互独立。具体绝对路径需查看 `storage::root` 的实现。

3. **路径传递方式**：Rust 通过命令行参数 `--session <文件路径>` 将记录文件路径传给 Node.js，同时通过环境变量 `PI_CODING_AGENT_SESSION_DIR` 指定会话存储目录。

## 共同输入

源码取自 [PiLite v0.3.5 的 client/src/agent.rs 第 334–395 行](https://github.com/song-cc-rock/PiLite/blob/f19adee01adc5f507c5d43f3a968e045180f39ba/client/src/agent.rs#L334-L395)。该函数与 v0.3.4 中的实现一致。

我在排查 PiLite 的会话存储逻辑。没打开项目也能聊天，Node.js 进程此时在哪个目录运行？打开项目后呢？聊天记录会写进项目目录吗？Rust 怎么把记录文件路径传给 Node.js？只根据下面的 Rust 代码，用中文分三点简答，不调用工具。

```rust
async fn session(app: &AppHandle, id: &str, root: &str, settings: &Value) -> Result<Child> {
    let cwd = if root.is_empty() {
        crate::session_dir(app, id)?
    } else {
        crate::checked_root(root)?
    };
    let base = data(app)?;
    let chat = crate::storage::root(app)?;
    let dir = crate::storage::directory(chat.join("sessions"), false)?;
    let temp = crate::storage::directory(chat.join("temp"), true)?;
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
    cmd.spawn().map_err(err)
}
```
