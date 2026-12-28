import assert from "node:assert/strict"
import { spawn } from "node:child_process"
import { once } from "node:events"
import { existsSync, mkdtempSync, rmSync } from "node:fs"
import { createServer } from "node:http"
import { tmpdir } from "node:os"
import { basename, dirname, join, resolve } from "node:path"
import { createInterface } from "node:readline"

const runtime = resolve(import.meta.dirname, "../runtime")
const temp = resolve(tmpdir())
const cwd = mkdtempSync(join(temp, "pilite-pi-"))
const target = join(cwd, "禁止写入.txt")
let calls = 0, failure

// 第一次要求写文件，第二次核对工具被拒绝后返回两段文本。
const server = createServer(async (req, res) => {
  try {
    assert.equal(req.url, "/v1/chat/completions")
    let raw = ""
    for await (const part of req.setEncoding("utf8")) raw += part
    const data = JSON.parse(raw)
    assert.equal(data.model, "mock")
    assert.equal(data.stream, true)
    const chunk = (delta, finish_reason = null) => res.write("data: " + JSON.stringify({
      id: "local-" + calls, object: "chat.completion.chunk", model: "mock",
      choices: [{ index: 0, delta, finish_reason }]
    }) + "\n\n")
    res.setHeader("Content-Type", "text/event-stream")
    if (++calls === 1) {
      assert(data.tools.some(tool => tool.function?.name === "write"))
      chunk({ role: "assistant", tool_calls: [{ index: 0, id: "call_1", type: "function",
        function: { name: "write", arguments: JSON.stringify({ path: target, content: "测试" }) } }] })
      chunk({}, "tool_calls")
    } else {
      assert.equal(calls, 2)
      assert(data.messages.some(m => m.role === "tool" && JSON.stringify(m.content).includes("未获用户授权")))
      chunk({ role: "assistant", content: "已拒绝" })
      chunk({ content: "写入。" })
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
  server.listen(0, "127.0.0.1")
  await once(server, "listening")
  // 只传入运行所需的环境变量，避免加载真实账号或模型配置。
  const pi = spawn(process.execPath, [
    join(runtime, "node_modules/@earendil-works/pi-coding-agent/dist/bundle/cli.js"),
    "--no-extensions", "--mode", "rpc", "-e", join(runtime, "approval.mjs")
  ], { cwd, windowsHide: true, stdio: ["pipe", "pipe", "inherit"], env: {
    PATH: process.env.PATH, SystemRoot: process.env.SystemRoot, COMSPEC: process.env.COMSPEC,
    HOME: cwd, USERPROFILE: cwd, APPDATA: cwd, LOCALAPPDATA: cwd, TEMP: cwd, TMP: cwd,
    PI_CODING_AGENT_DIR: join(cwd, "agent"), PI_OFFLINE: "1",
    PILITE_PROVIDER: JSON.stringify({ api: "openai-completions",
      baseUrl: "http://127.0.0.1:" + server.address().port + "/v1", key: "", models: ["mock"] })
  } })
  const closed = once(pi, "close")
  const timer = setTimeout(() => { failure ??= Error("Pi RPC 测试超时"); pi.kill() }, 20000)
  const send = packet => pi.stdin.write(JSON.stringify(packet) + "\n")
  const text = []
  let ready = false, confirmed = false, blocked = false, settled = false
  try {
    send({ type: "get_available_models", id: "1" })
    for await (const line of createInterface({ input: pi.stdout })) {
      const event = JSON.parse(line)
      if (event.type === "response") {
        assert(event.success, event.error)
        if (event.command === "get_available_models") {
          assert(ready && event.data.models.some(m => m.provider === "pilite" && m.id === "mock"))
          send({ type: "set_model", id: "2", provider: "pilite", modelId: "mock" })
        } else if (event.command === "set_model") send({ type: "prompt", id: "3", message: "测试工具审批" })
      } else if (event.type === "extension_ui_request") {
        if (event.statusKey === "pilite-approval") ready = event.statusText === "ready"
        if (event.method === "confirm") {
          assert(event.title.includes("write") && event.message.includes(target))
          confirmed = true
          send({ type: "extension_ui_response", id: event.id, confirmed: false })
        }
      } else if (event.type === "message_end" && event.message.role === "toolResult") {
        blocked = event.message.toolName === "write" && event.message.isError
      } else if (event.assistantMessageEvent?.type === "text_delta") text.push(event.assistantMessageEvent.delta)
      else if (event.type === "agent_settled") { settled = true; pi.stdin.end() }
    }
    if (failure) throw failure
    assert.equal((await closed)[0], 0)
    assert(confirmed && blocked && settled && !existsSync(target))
    assert.deepEqual(text, ["已拒绝", "写入。"])
    console.log("Pi 离线验证通过：自定义模型、写入审批、流式响应、任务结束。")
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
