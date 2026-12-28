import { realpathSync, statSync } from "node:fs"
import { isAbsolute, join, relative } from "node:path"
import {
  createAgentSessionFromServices, createAgentSessionRuntime, createAgentSessionServices,
  getAgentDir, hasTrustRequiringProjectResources, initTheme, parseArgs, ProjectTrustStore,
  runRpcMode, SessionManager, SettingsManager
} from "@earendil-works/pi-coding-agent"
import { InMemorySettingsStorage } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/settings-manager.js"
import { applyHttpProxySettings, configureHttpDispatcher } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/http-dispatcher.js"
import approval from "./approval.mjs"

// 在加载项目资源前取出临时密钥，只交给 Pi 的进程内凭据存储。
const keys = new Map()
for (const { id, key } of [JSON.parse(process.env.PILITE_PROVIDER || "[]")].flat()) {
  if (!key) continue
  keys.set(id ?? "pilite", process.env[key])
  delete process.env[key]
}

const args = parseArgs(process.argv.slice(2))
if (args.diagnostics.some(d => d.type === "error")) throw Error("Pi 启动参数无效")
const cwd = process.cwd(), agentDir = getAgentDir()
const config = SettingsManager.create(cwd, agentDir, { projectTrusted: false })
const sessionDir = process.env.PI_CODING_AGENT_SESSION_DIR || config.getSessionDir()
const sessionManager = args.session ? SessionManager.open(args.session, sessionDir, cwd) : SessionManager.create(cwd, sessionDir)
if (!process.env.PILITE_PROXY) applyHttpProxySettings(config.getGlobalSettings().httpProxy)
configureHttpDispatcher(config.getHttpIdleTimeoutMs())

// 旧版 Git 的 GIT_SHELL_PATH 只返回 /bin/sh，Pi 会误选 System32 下的 WSL 启动器。
function gitBash(cwd) {
  for (const entry of (process.env.PATH ?? "").split(";")) {
    const dir = entry.replace(/^"(.+)"$/, "$1")
    if (!/^[a-z]:[\\/].*[\\/](cmd|bin)[\\/]?$/i.test(dir)) continue
    try {
      if (!statSync(join(dir, "git.exe")).isFile()) continue
      const bash = realpathSync(join(dir, "../bin/bash.exe"))
      const path = relative(realpathSync(cwd), bash)
      if ((isAbsolute(path) || path.startsWith("..\\")) && statSync(bash).isFile()) return bash
    } catch { /* 跳过不存在或不可访问的安装目录。 */ }
  }
}

const runtime = await createAgentSessionRuntime(async ({ cwd, sessionManager, sessionStartEvent }) => {
  // 队列模式的官方 RPC 会保存设置。隔离全局与项目配置的副本，避免改动本机 Pi。
  const projectTrusted = new ProjectTrustStore(agentDir).get(cwd) ??
    (!hasTrustRequiringProjectResources(cwd) || config.getDefaultProjectTrust() === "always")
  const source = SettingsManager.create(cwd, agentDir, { projectTrusted })
  const memory = new InMemorySettingsStorage()
  const settings = source.getGlobalSettings()
  if (process.platform === "win32" && !source.getShellPath()) settings.shellPath = gitBash(cwd)
  memory.withLock("global", () => JSON.stringify(settings))
  memory.withLock("project", () => JSON.stringify(source.getProjectSettings()))
  const services = await createAgentSessionServices({
    cwd, agentDir, settingsManager: SettingsManager.fromStorage(memory, { projectTrusted }),
    modelRuntimeSignal: AbortSignal.timeout(15000),
    resourceLoaderOptions: {
      noExtensions: true, noSkills: args.noSkills, additionalSkillPaths: args.skills,
      extensionFactories: [pi => approval(pi, args.unknownFlags.has("cache-miss"))]
    }
  })
  for (const [id, key] of keys) await services.modelRuntime.setRuntimeApiKey(id, key)
  const created = await createAgentSessionFromServices({
    services, sessionManager, sessionStartEvent, tools: args.tools, noTools: args.noTools ? "all" : undefined
  })
  return { ...created, services, diagnostics: services.diagnostics }
}, { cwd, agentDir, sessionManager })
initTheme(runtime.services.settingsManager.getTheme(), false)
await runRpcMode(runtime)
