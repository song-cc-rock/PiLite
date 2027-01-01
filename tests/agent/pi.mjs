import assert from "node:assert/strict"
import { execFileSync, spawn } from "node:child_process"
import { once } from "node:events"
import { existsSync, linkSync, mkdirSync, mkdtempSync, readFileSync, rmSync, symlinkSync, writeFileSync } from "node:fs"
import { createServer } from "node:http"
import { tmpdir } from "node:os"
import { basename, dirname, join, resolve } from "node:path"
import { createInterface } from "node:readline"

import { pathToFileURL } from 'node:url'

const runtime = process.argv.includes('--installed') ? dirname(process.execPath) : resolve(import.meta.dirname, '../../agent')
if (process.argv.includes('--packaged')) {
  const node = resolve(import.meta.dirname, '../../dist/runtime', process.platform === 'win32' ? 'node.exe' : 'node')
  execFileSync(node, [import.meta.filename, '--installed'], { stdio: 'inherit', timeout: 120000 })
  process.exit(0)
}
const windows = process.platform === 'win32'
const shellTool = windows ? 'powershell' : 'bash'
const allowedCommand = windows
  ? "if ($env:PILITE_API_KEY_0) { throw '凭据未隔离' }; Write-Output 'pilite-ok'"
  : 'test -z "$PILITE_API_KEY_0" && printf "%s" pilite-ok'
const temp = resolve(tmpdir())
const cwd = mkdtempSync(join(temp, "pilite-pi-"))
const target = join(cwd, "禁止写入.txt")
const settings = join(cwd, "agent", "settings.json")
const sessions = join(cwd, "PiLite", "sessions")
const skill = join(cwd, "pilite-test", "SKILL.md")
// 用 1×1 PNG 验证 Pi 实际发出了图片，而非不支持图片时的占位文本。
const image = { type: "image", mimeType: "image/png", data: "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGOI0EkGAAHHAOjf8EfzAAAAAElFTkSuQmCC" }
const imagePart = { type: "image_url", image_url: { url: "data:image/png;base64," + image.data } }
const hasGitBash = process.platform === "win32" && (process.env.PATH ?? "").split(";").some(dir =>
  existsSync(join(dir, "git.exe")) && existsSync(join(dir, "../bin/bash.exe")))
let calls = 0, failure

async function checkApprovals() {
  const root = join(cwd, "项目"), outside = join(cwd, "项目外")
  for (const dir of ["src", ".pi", "links"]) mkdirSync(join(root, dir), { recursive: true })
  mkdirSync(outside)
  const file = "src/示例.cs"
  for (const path of [file, "src/Workspace.xaml", ".pi/配置.md", ".env", "settings.json", "../项目外/外部.md"])
    writeFileSync(join(root, path), "测试")
  linkSync(join(outside, "外部.md"), join(root, "links/硬链接.md"))
  symlinkSync(outside, join(root, "links/目录"), "junction")
  // 每个档位独立加载扩展，只观察审批决定，不执行模拟工具。
  delete process.env.PILITE_PROVIDER
  delete process.env.PILITE_WINDOWS
  for (const mode of ["ask", "auto", "full", "unknown"]) {
    process.env.PILITE_APPROVAL = mode
    const { default: approval } = await import(pathToFileURL(join(runtime, 'approval.mjs')).href + '?mode=' + mode)
    assert.equal(process.env.PILITE_APPROVAL, undefined)
    let call
    approval({ on: (name, handler) => { if (name === "tool_call") call = handler } })
    const check = async (toolName, input, safe = false) => {
      let asked = false
      const ctx = { cwd: root, hasUI: true, ui: { confirm(_, message) {
        asked = true
        if (toolName === "web_search") assert(message.includes("FreeSerp · " + input.query))
        if (toolName === "web_fetch") assert(message.includes(input.url))
        return false
      } } }
      const decision = await call({ toolName, input }, ctx)
      const expected = mode !== "full" && !(mode === "auto" && safe)
      assert.equal(asked, expected, mode + " " + toolName + " " + JSON.stringify(input))
      assert.equal(!!decision?.block, expected)
    }
    await check("read", { path: file }, true)
    await check("read", { path: join(root, file) }, true)
    await check("ls", {}, true)
    await check("ls", { path: "src" }, true)
    await check("ls", { path: "links" })
    for (const path of [".env", "settings.json", ".pi/配置.md", "../项目外/外部.md", join(outside, "外部.md"),
      "links/硬链接.md", "links/目录/外部.md", "src/示例.cs:附加.txt", "不存在.md"]) await check("read", { path })
    for (const name of ["write", "edit", "grep", "find", "custom"]) await check(name, { path: file, pattern: "." })
    await check("bash", { command: "pwd" })
    await check("powershell", { command: "Get-Location" })
    await check("web_search", { query: "PiLite 桌面版" })
    await check("web_fetch", { url: "https://example.org/" })
    for (const shell of ["bash", "powershell"]) {
      for (const command of [
        "git status -sb; git diff -- src/Workspace.xaml; git remote -v; git log -1 --oneline",
        "git status --short && git diff --cached --stat", "git diff -- src/示例.cs src/Workspace.xaml"
      ]) await check(shell, { command }, true)
      for (const command of [
        "git status; git add .", "git remote set-url origin other", "git diff --ext-diff",
        "git log --output=log.txt", "git -c core.pager=other log", "git status > out", "git status | other",
        "git status\nother", "git status && other", "git diff -- $(other)", "git diff -- src/`other`.cs",
        "git diff --no-index -- a b", "git diff -- .env", "git diff -- ../项目外/外部.md",
        "git diff -- C:/外部.md", "git diff -- links/目录/外部.md", "git diff -- links/硬链接.md"
      ]) await check(shell, { command })
    }
  }
}

// 仅用临时目录和本机模拟接口验证工具范围、拒绝和允许执行、两类消息的交付时机。
const server = createServer(async (req, res) => {
  try {
    assert.equal(req.url, "/v1/chat/completions")
    assert.equal(req.headers.authorization, "Bearer !mock$test")
    assert.equal(req.headers["x-pilite"], "!literal$PATH")
    let raw = ""
    for await (const part of req.setEncoding("utf8")) raw += part
    const data = JSON.parse(raw)
    assert.equal(data.model, "mock")
    assert.equal(data.stream, true)
    const chunk = (delta, finish_reason = null) => res.write("data: " + JSON.stringify({
      id: "local-" + calls, object: "chat.completion.chunk", model: "mock",
      choices: [{ index: 0, delta, finish_reason }],
      usage: { prompt_tokens: 24000, completion_tokens: 10, prompt_tokens_details: { cached_tokens: calls === 1 ? 23000 : 0 } }
    }) + "\n\n")
    res.setHeader("Content-Type", "text/event-stream")
    if (++calls === 1) {
      assert.deepEqual(data.messages.at(-1).content, [imagePart])
      assert.deepEqual(data.tools.map(t => t.function.name).sort(), [shellTool, "read", "web_fetch", "web_search", "write"])
      const actions = [["write", { path: target, content: "测试" }], [shellTool, { command: "echo '禁止执行'" }],
        [shellTool, { command: allowedCommand }]]
      chunk({ role: "assistant", tool_calls: actions.map(([name, args], index) => ({
        index, id: "call_" + index, type: "function", function: { name, arguments: JSON.stringify(args) }
      })) })
      chunk({}, "tool_calls")
    } else if (calls === 2) {
      const results = data.messages.filter(m => m.role === "tool").map(m => JSON.stringify(m.content))
      assert.equal(results.filter(t => t.includes("未获用户授权")).length, 2)
      assert(results.some(t => t.includes("pilite-ok")))
      assert(raw.includes("立即引导") && !raw.includes("后续消息"))
      chunk({ role: "assistant", content: "已拒绝" })
      chunk({ content: "写入。" })
      chunk({}, "stop")
    } else {
      assert.equal(calls, 3)
      assert(raw.includes("后续消息一") && raw.includes("后续消息二"))
      const mixed = data.messages.find(m => m.content?.some?.(part => part.text === "后续消息一"))
      assert.deepEqual(mixed.content, [{ type: "text", text: "后续消息一" }, imagePart])
      chunk({ role: "assistant", content: "已处理后续消息。" })
      chunk({}, "stop")
    }
    res.end("data: [DONE]\n\n")
  } catch (error) {
    failure = error
    res.statusCode = 400
    res.end("模拟请求验证失败")
  }
})

try {
  await checkApprovals()
  mkdirSync(dirname(settings))
  writeFileSync(settings, "{}")
  // 新装不自动连接环境中的凭据。订阅失效时不可以同名的 API Key 替代。
  const catalog = (saved, refresh = "") => JSON.parse(execFileSync(process.execPath, [
    join(runtime, "catalog.mjs"), JSON.stringify([["openai", "deepseek"], saved, false, refresh])
  ], { cwd, windowsHide: true, env: {
    SystemRoot: process.env.SystemRoot, HOME: cwd, USERPROFILE: cwd, PI_CODING_AGENT_DIR: dirname(settings),
    PILITE_CATALOG: join(cwd, "models-store.json"), OPENAI_API_KEY: "test", PI_OFFLINE: "1", PILITE_SYNC_KEY: "test"
  } }))
  assert.deepEqual(catalog([]).Available, [])
  const list = catalog([["openai", "oauth"], ["deepseek", "api_key"]], "deepseek")
  assert.ok(list.Offline && list.Reserved.includes("openai") && list.Available.length > 0)
  assert.ok(list.Available.every(m => m.Id.startsWith("deepseek/")))
  assert.ok(list.Builtins.some(m => m.Id.startsWith("openai/")))
  mkdirSync(dirname(skill))
  writeFileSync(skill, "---\nname: pilite-test\ndescription: 离线测试\n---\n示例")
  server.listen(0, "127.0.0.1")
  await once(server, "listening")
  // 只传入运行所需的环境变量，避免加载真实账号或模型配置。
  const start = (...args) => spawn(process.execPath, [
    join(runtime, "session.mjs"), "--no-extensions", "--tools", `read,write,${shellTool},web_search,web_fetch`, "--cache-miss",
    "--no-skills", "--skill", skill, ...args
  ], { cwd, windowsHide: true, stdio: ["pipe", "pipe", "inherit"], env: {
    PATH: process.env.PATH, SystemRoot: process.env.SystemRoot, COMSPEC: process.env.COMSPEC,
    HOME: cwd, USERPROFILE: cwd, APPDATA: cwd, LOCALAPPDATA: cwd, TEMP: cwd, TMP: cwd,
    PI_CODING_AGENT_DIR: join(cwd, "agent"), PI_CODING_AGENT_SESSION_DIR: sessions, PI_OFFLINE: "1",
    PILITE_API_KEY_0: "!mock$test",
    PILITE_PROVIDER: JSON.stringify({ api: "openai-completions", headers: JSON.stringify({ "X-PiLite": "!literal$PATH" }),
      baseUrl: "http://127.0.0.1:" + server.address().port + "/v1", key: "PILITE_API_KEY_0", models: ["mock"] })
  } })
  const pi = start()
  const closed = once(pi, "close")
  const timer = setTimeout(() => { failure ??= Error("Pi RPC 测试超时"); pi.kill() }, 45000)
  const send = packet => pi.stdin.write(JSON.stringify(packet) + "\n")
  const text = []
  let ready = false, approved, missed = false, settled = false, saved
  try {
    const catalog = { type: "get_available_models", id: "1" }
    send(hasGitBash ? { type: "bash", command: 'printf "%s" "$MSYSTEM"', excludeFromContext: true } : catalog)
    for await (const line of createInterface({ input: pi.stdout })) {
      const event = JSON.parse(line)
      if (event.type === "response") {
        assert(event.success, event.error)
        if (event.command === "bash") {
          assert.match(event.data.output, /^(MINGW|UCRT|CLANG|MSYS)/)
          console.log("Git Bash 环境验证通过", event.data.output)
          send(catalog)
        } else if (event.command === "get_available_models") {
          assert(ready && event.data.models.some(m => m.provider === "pilite" && m.id === "mock" && m.input.includes("image")))
          send({ type: "set_model", id: "2", provider: "pilite", modelId: "mock" })
        } else if (event.command === "set_model") send({ type: "get_commands" })
        else if (event.command === "get_commands") {
          assert(event.data.commands.some(c => c.name === "skill:pilite-test" && c.source === "skill" && c.description === "离线测试"))
          send({ type: "set_steering_mode", mode: "all" })
        } else if (event.command === "set_steering_mode") send({ type: "set_follow_up_mode", mode: "all" })
        else if (event.command === "set_follow_up_mode") send({ type: "get_state" })
        else if (event.command === "get_state") {
          saved = event.data.sessionFile
          assert.equal(dirname(saved), sessions)
          assert.equal(event.data.steeringMode, "all")
          assert.equal(event.data.followUpMode, "all")
          send({ type: "prompt", id: "3", message: "", images: [image] })
        }
      } else if (event.type === "extension_ui_request") {
        if (event.statusKey === "pilite-approval") ready = event.statusText === "ready"
        if (event.statusKey === "pilite-cache-miss") missed = true
        if (event.method === "confirm") {
          if (event.title.includes(shellTool) && event.message.endsWith(allowedCommand)) {
            approved = event.id
            send({ type: "prompt", message: "立即引导", streamingBehavior: "steer" })
            send({ type: "prompt", message: "后续消息一", images: [image], streamingBehavior: "followUp" })
            send({ type: "prompt", message: "后续消息二", streamingBehavior: "followUp" })
          } else {
            assert(event.message.includes(target) || event.message.includes("禁止执行"))
            send({ type: "extension_ui_response", id: event.id, confirmed: false })
          }
        }
      } else if (event.type === "queue_update" && event.steering.length === 1 && event.followUp.length === 2) {
        send({ type: "extension_ui_response", id: approved, confirmed: true })
      } else if (event.assistantMessageEvent?.type === "text_delta") text.push(event.assistantMessageEvent.delta)
      else if (event.type === "agent_settled") { settled = true; pi.stdin.end() }
    }
    if (failure) throw failure
    assert.equal((await closed)[0], 0)
    assert(approved && missed && settled && !existsSync(target))
    assert.equal(readFileSync(settings, "utf8"), "{}")
    assert.deepEqual(text, ["已拒绝", "写入。", "已处理后续消息。"])
    const before = readFileSync(saved)
    const resumed = start("--session", saved)
    const finished = once(resumed, "close")
    const lines = createInterface({ input: resumed.stdout })[Symbol.asyncIterator]()
    async function request(type, args = {}) {
      resumed.stdin.write(JSON.stringify({ type, ...args }) + "\n")
      while (true) {
        const event = JSON.parse((await lines.next()).value)
        if (event.type !== "response") continue
        assert.equal(event.command, type)
        assert(event.success, event.error)
        return event.data
      }
    }
    try {
      const { entries } = await request("get_entries")
      assert(entries.some(entry => entry.message?.content?.some?.(part => part.text === "已处理后续消息。")))
      const parts = entries.filter(e => e.message?.role === "user").flatMap(e => e.message.content)
      assert.deepEqual(parts.filter(part => part.type === "image"), [image, image])
      assert.equal((await request("get_last_assistant_text")).text, "已处理后续消息。")
      const stats = await request("get_session_stats")
      assert(stats.userMessages > 0 && stats.assistantMessages > 0 && stats.tokens.total > 0 && stats.toolCalls === 3)
      assert.equal((await request("clone")).cancelled, false)
      await request("set_session_name", { name: "独立副本" })
      await request("set_auto_compaction", { enabled: false })
      const clone = await request("get_state")
      assert.notEqual(clone.sessionFile, saved)
      assert.equal(dirname(clone.sessionFile), sessions)
      assert.equal(clone.sessionName, "独立副本")
      assert.equal(clone.autoCompactionEnabled, false)
      assert.equal((await request("get_last_assistant_text")).text, "已处理后续消息。")
    } finally {
      resumed.stdin.end()
      assert.equal((await finished)[0], 0)
    }
    assert.equal(readFileSync(settings, "utf8"), "{}")
    assert.deepEqual(readFileSync(saved), before)
    assert.equal(calls, 3)
    console.log(`Pi 离线验证通过。覆盖独立会话存储与恢复、纯图与图文、三档工具审批、项目边界、自定义模型、技能、${shellTool}、消息队列、流式响应、缓存提示和配置隔离。`)
  } finally {
    clearTimeout(timer)
    if (pi.exitCode == null) pi.kill()
    await closed
  }
} finally {
  server.close()
  server.closeAllConnections()
  assert(dirname(cwd) === temp && /^pilite-pi-[a-zA-Z0-9]{6}$/.test(basename(cwd)))
  rmSync(cwd, { recursive: true, force: true, maxRetries: 3 })
}
