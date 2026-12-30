import { realpathSync, statSync } from "node:fs"
import { isAbsolute, join, relative } from "node:path"
// 每个会话都常驻一个进程，按需导入，避免经总入口加载交互式终端和可选扩展。
import { parseArgs } from "./node_modules/@earendil-works/pi-coding-agent/dist/cli/args.js"
import { getAgentDir } from "./node_modules/@earendil-works/pi-coding-agent/dist/config.js"
import {
  createAgentSessionFromServices, createAgentSessionRuntime, createAgentSessionServices
} from "./node_modules/@earendil-works/pi-coding-agent/dist/core/sdk.js"
import { hasTrustRequiringProjectResources, ProjectTrustStore } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/trust-manager.js"
import { initTheme } from "./node_modules/@earendil-works/pi-coding-agent/dist/modes/interactive/theme/theme.js"
import { runRpcMode } from "./node_modules/@earendil-works/pi-coding-agent/dist/modes/rpc/rpc-mode.js"
import { SessionManager } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/session-manager.js"
import { InMemorySettingsStorage, SettingsManager } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/settings-manager.js"
import { ModelRuntime } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/model-runtime.js"
import { ModelConfig } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/model-config.js"
import { FileModelsStore } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/models-store.js"
import { AuthStorage } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/auth-storage.js"
import { applyHttpProxySettings, configureHttpDispatcher } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/http-dispatcher.js"
import approval from "./approval.mjs"
import { webTools } from "./web.mjs"
import { activePlugins, pluginTools } from "./plugins.mjs"

// 在加载项目资源前取出临时密钥，只交给 Pi 的进程内凭据存储。
const subagents = JSON.parse(process.env.PILITE_SUBAGENTS || "null")
delete process.env.PILITE_SUBAGENTS
const keys = new Map()
const providers = [JSON.parse(process.env.PILITE_PROVIDER || "[]")].flat()
delete process.env.PILITE_PROVIDER
const importing = process.env.PILITE_IMPORT_PI === "1"
const legacy = importing || providers.some(p => p.api === "pi")
const local = new Set(providers.filter(p => p.api !== "pi").map(p => p.id ?? "pilite"))
for (const { id, key, api } of providers) {
  if (!key) continue
  if (api !== "oauth" && api !== "pi" && process.env[key]) keys.set(id ?? "pilite", process.env[key])
  delete process.env[key]
}

const args = parseArgs(process.argv.slice(2))
if (args.diagnostics.some(d => d.type === "error")) throw Error("Pi 启动参数无效")
const cwd = process.cwd(), agentDir = getAgentDir()
const pluginFile = process.env.PILITE_PLUGIN_FILE
delete process.env.PILITE_PLUGIN_FILE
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
  const modelRuntime = await ModelRuntime.create({
    modelsPath: legacy && !local.size ? undefined : null, refreshOnCreate: false,
    modelsStore: process.env.PILITE_CATALOG ? new FileModelsStore(process.env.PILITE_CATALOG) : undefined,
    credentials: legacy || providers.some(p => p.api === "oauth") ? undefined : AuthStorage.inMemory()
  })
  // 混用旧配置时只导入保留的 Pi 供应商，避免 models.json 覆盖新凭据的请求地址。
  if (legacy && local.size) {
    const config = await ModelConfig.load(join(agentDir, "models.json"))
    const ids = config.getProviderIds().filter(id => !local.has(id) && (importing || providers.some(p => p.id === id)))
    if (ids.length) {
      const pi = await ModelRuntime.create({ credentials: AuthStorage.inMemory(), refreshOnCreate: false })
      for (const id of ids) {
        const provider = pi.getProvider(id)
        if (provider) modelRuntime.registerNativeProvider(provider)
      }
      await pi.dispose()
    }
  }
  // 订阅只认 OAuth。账号退出或改用密钥后，不借用环境变量或 Pi 保存的密钥。
  for (const { id, api } of providers) {
    const provider = modelRuntime.getProvider(id)
    if (provider && (api === "oauth" || api === "api_key" && !keys.has(id))) {
      const auth = api === "oauth" ? { oauth: provider.auth.oauth } : {}
      modelRuntime.registerNativeProvider({ ...provider, auth })
    }
  }
  const plugins = activePlugins(pluginFile, cwd)
  const services = await createAgentSessionServices({
    modelRuntime,
    cwd, agentDir, settingsManager: SettingsManager.fromStorage(memory, { projectTrusted }),
    modelRuntimeSignal: AbortSignal.timeout(15000),
    resourceLoaderOptions: {
      // Keep automatic extension discovery off, including project extensions.
      noExtensions: true, additionalExtensionPaths: plugins.flatMap(p => p.Extensions),
      noSkills: args.noSkills, additionalSkillPaths: [...(args.skills ?? []), ...(args.noSkills ? [] : plugins.flatMap(p => p.Skills))],
      additionalPromptTemplatePaths: plugins.flatMap(p => p.Prompts),
      extensionFactories: [pi => approval(pi, args.unknownFlags.has("cache-miss"), providers)]
    }
  })
  for (const [id, key] of keys) await modelRuntime.setRuntimeApiKey(id, key)
  const customTools = webTools.filter(tool => args.tools?.includes(tool.name))
  let tools = args.tools
  if (plugins.length && tools?.length && !args.noTools) {
    const reserved = new Set(['Agent', 'bash', 'powershell', 'read', 'ls', 'grep', 'find', 'edit', 'write', ...webTools.map(t => t.name)])
    tools = [...tools, ...pluginTools(pluginFile, plugins, services.resourceLoader.getExtensions(), reserved)]
  }
  if (subagents?.Enabled && !args.noTools && tools?.length) {
    const { agentTool } = await import("./subagents.mjs")
    const delegate = agentTool(subagents, () => created.session.agent, modelRuntime)
    if (delegate) { customTools.push(delegate); tools = [...tools, delegate.name] }
  }
  const created = await createAgentSessionFromServices({
    services, sessionManager, sessionStartEvent, tools, noTools: args.noTools ? "all" : undefined,
    customTools
  })
  return { ...created, services, diagnostics: services.diagnostics }
}, { cwd, agentDir, sessionManager })
initTheme(runtime.services.settingsManager.getTheme(), false)
await runRpcMode(runtime)
