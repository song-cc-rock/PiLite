import { once } from "node:events"
import { SettingsManager } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/settings-manager.js"
import { ModelRuntime } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/model-runtime.js"
import { applyHttpProxySettings, configureHttpDispatcher } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/http-dispatcher.js"

// 取消、关闭设置或退出客户端时，关闭回调监听。凭据始终由 Pi 保存。
const cancel = new AbortController()
process.stdin.once("end", () => cancel.abort()).resume()
try {
  const settings = SettingsManager.create(process.cwd(), undefined, { projectTrusted: false })
  if (!process.env.PILITE_PROXY) applyHttpProxySettings(settings.getGlobalSettings().httpProxy)
  configureHttpDispatcher(settings.getHttpIdleTimeoutMs())
  const runtime = await ModelRuntime.create({ modelsPath: null, refreshOnCreate: false })
  await runtime.login("openai", "oauth", {
    signal: AbortSignal.any([cancel.signal, AbortSignal.timeout(300000)]),
    notify(event) {
      if (event.type === "auth_url") process.stdout.write(event.url + "\n")
    },
    // 桌面端使用浏览器自动回调，不收集手工粘贴的授权码。
    async prompt({ signal }) {
      signal.throwIfAborted()
      await once(signal, "abort")
      throw signal.reason
    }
  }, { getDeviceId: () => settings.getOrCreateDeviceId() })
} catch {
  process.exitCode = cancel.signal.aborted ? 2 : 1
} finally {
  process.stdin.destroy()
}
