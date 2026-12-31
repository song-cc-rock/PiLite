import { once } from "node:events"
import { createInterface } from "node:readline"
import { SettingsManager } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/settings-manager.js"
import { ModelRuntime } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/model-runtime.js"
import { applyHttpProxySettings, configureHttpDispatcher } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/http-dispatcher.js"

const provider = process.argv[2]
if (!["openai", "anthropic", "github-copilot", "kimi-coding"].includes(provider)) process.exit(1)

// 只通过父子进程管道传递授权步骤，令牌和凭据保存由 Pi 处理。
const input = createInterface({ input: process.stdin, terminal: false })
const cancel = new AbortController()
const signal = AbortSignal.any([cancel.signal, AbortSignal.timeout(300000)])
input.once("close", () => cancel.abort())
const send = step => process.stdout.write(JSON.stringify(step) + "\n")
try {
  const settings = SettingsManager.create(process.cwd(), undefined, { projectTrusted: false })
  if (!process.env.PILITE_PROXY) applyHttpProxySettings(settings.getGlobalSettings().httpProxy)
  configureHttpDispatcher(settings.getHttpIdleTimeoutMs())
  const runtime = await ModelRuntime.create({ modelsPath: null, refreshOnCreate: false })
  await runtime.login(provider, "oauth", {
    signal,
    notify(event) {
      const { type } = event
      if (type === "auth_url") send({ type, url: event.url })
      if (type === "device_code") send({ type, url: event.verificationUri, code: event.userCode })
    },
    async prompt(step) {
      signal.throwIfAborted()
      if (provider === "github-copilot" && step.type === "text") return ""
      if (provider === "anthropic" && step.type === "select") return "browser"
      if (step.type !== "manual_code") throw new Error("不支持的授权步骤")
      const pending = step.signal ? AbortSignal.any([step.signal, signal]) : signal
      send({ type: step.type })
      const [code] = await once(input, "line", { signal: pending })
      return code
    }
  }, { getDeviceId: () => settings.getOrCreateDeviceId() })
  await settings.flush()
} catch {
  process.exitCode = cancel.signal.aborted ? 2 : 1
} finally {
  input.close()
  process.stdin.destroy()
}
