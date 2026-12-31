import { ModelRuntime } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/model-runtime.js"
import { ReadOnlyAuthStorage } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/auth-storage.js"
import { FileModelsStore } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/models-store.js"
import { configureHttpDispatcher } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/http-dispatcher.js"

// 内置目录只用于添加入口和已保存的密钥。未经选择的本机账号不进入模型选择器。
const [ids, saved, legacy, refresh] = JSON.parse(process.argv[2])
const credentials = new ReadOnlyAuthStorage()
const modelsStore = process.env.PILITE_CATALOG ? new FileModelsStore(process.env.PILITE_CATALOG) : undefined
const runtime = await ModelRuntime.create({ credentials, modelsPath: null, modelsStore, refreshOnCreate: false })
const selected = new Map(saved)
let Auth = {}, ImportFailed = false
try { Auth = Object.fromEntries((await credentials.list()).map(c => [c.providerId, c.type])) }
catch { ImportFailed = true }
let Offline = false
if (modelsStore) await runtime.refresh({ providers: ids, allowNetwork: false })
if (refresh && ids.includes(refresh) && selected.has(refresh) &&
    (selected.get(refresh) !== "oauth" || Auth[refresh] === "oauth")) {
  const key = process.env.PILITE_SYNC_KEY
  delete process.env.PILITE_SYNC_KEY
  if (key) await runtime.setRuntimeApiKey(refresh, key)
  try {
    configureHttpDispatcher()
    const result = await runtime.refresh({ providers: [refresh], force: true, signal: AbortSignal.timeout(8000) })
    Offline = !!process.env.PI_OFFLINE || result.aborted || result.errors.size > 0
  } catch { Offline = true }
}
const rows = models => models.map(m => ({
  Id: m.provider + "/" + m.id, Name: m.name || m.id, ContextWindow: m.contextWindow || null
}))
const Builtins = rows(ids.flatMap(id => runtime.getModels(id)))
const Available = []
for (const [id, method] of selected) {
  if (method === "api_key") Available.push(...rows(runtime.getModels(id)))
  if (method === "oauth" && Auth[id] === "oauth") Available.push(...rows(await runtime.getAvailable(id)))
}
if (legacy || [...selected.values()].includes("pi")) {
  try {
    const pi = await ModelRuntime.create({ credentials, modelsStore, refreshOnCreate: false })
    if (pi.getError()) throw Error("无法读取本机 Pi 模型")
    Available.push(...rows((await pi.getAvailable()).filter(m =>
      selected.get(m.provider) === "pi" || legacy && !selected.has(m.provider))))
  } catch { ImportFailed = true }
}
process.stdout.write(JSON.stringify({ Available, Builtins, Auth, Offline, ImportFailed, Reserved: runtime.getProviders().map(p => p.id) }))
