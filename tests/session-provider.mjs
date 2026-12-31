import assert from "node:assert/strict"
import { spawnSync } from "node:child_process"
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs"
import { tmpdir } from "node:os"
import { dirname, join, resolve } from "node:path"

const cwd = mkdtempSync(join(tmpdir(), "pilite-auth-"))
const agent = join(cwd, "agent")
try {
  mkdirSync(agent)
  // 失效订阅、有效订阅、独立密钥和旧配置同时存在。只读 RPC 目录，不调用模型。
  const auth = JSON.stringify({
    openai: { type: "api_key", key: "external" },
    "kimi-coding": { type: "oauth", access: "test", refresh: "test", expires: Date.now() + 3600000 }
  })
  writeFileSync(join(agent, "auth.json"), auth)
  writeFileSync(join(agent, "models.json"), JSON.stringify({ providers: {
    deepseek: { baseUrl: "https://wrong.invalid" },
    demo: { api: "openai-completions", baseUrl: "https://demo.invalid", apiKey: "test", models: [{ id: "demo" }] }
  } }))
  const providers = [
    { id: "openai", api: "oauth" }, { id: "anthropic", api: "oauth" }, { id: "kimi-coding", api: "oauth" },
    { id: "minimax-cn", api: "api_key" }, { id: "deepseek", api: "api_key", key: "PILITE_API_KEY_0" },
    { id: "demo", api: "pi" }
  ]
  const result = spawnSync(process.execPath, [resolve(import.meta.dirname, "../src-tauri/agent/session.mjs"),
    "--no-extensions", "--no-skills", "--no-tools"], {
    cwd, windowsHide: true, encoding: "utf8", timeout: 30000, maxBuffer: 4 * 1024 * 1024,
    input: '{"type":"get_available_models"}\n',
    env: {
      PATH: process.env.PATH, SystemRoot: process.env.SystemRoot, COMSPEC: process.env.COMSPEC,
      HOME: cwd, USERPROFILE: cwd, APPDATA: cwd, LOCALAPPDATA: cwd, TEMP: cwd, TMP: cwd,
      PI_CODING_AGENT_DIR: agent, PI_CODING_AGENT_SESSION_DIR: join(cwd, "sessions"), PI_OFFLINE: "1",
      ANTHROPIC_API_KEY: "external", MINIMAX_CN_API_KEY: "external",
      PILITE_API_KEY_0: "local", PILITE_PROVIDER: JSON.stringify(providers)
    }
  })
  assert.equal(result.status, 0, result.stderr || result.error?.message)
  const reply = result.stdout.trim().split("\n").map(JSON.parse).find(event => event.command === "get_available_models")
  assert(reply?.success, reply?.error)
  const models = reply.data.models
  assert.deepEqual(new Set(models.map(m => m.provider)), new Set(["deepseek", "kimi-coding", "demo"]))
  assert(models.some(m => m.provider === "deepseek" && m.baseUrl === "https://api.deepseek.com"))
  assert.equal(readFileSync(join(agent, "auth.json"), "utf8"), auth)
  console.log("订阅、内置密钥和旧版供应商已隔离")
} finally {
  if (dirname(cwd) === resolve(tmpdir())) rmSync(cwd, { recursive: true, force: true })
}
