export default function (pi) {
  const windows = JSON.parse(process.env.PILITE_WINDOWS || "{}")
  const custom = JSON.parse(process.env.PILITE_PROVIDER || "[]")
  const windowFor = (provider, id) => {
    const value = windows[provider + "/" + id]
    return Number.isSafeInteger(value) && value > 0 ? value : undefined
  }
  for (const { id, name, api, baseUrl, key, models } of [custom].flat()) {
    const provider = id ?? "pilite"
    pi.registerProvider(provider, {
      name, api, baseUrl, apiKey: key ? "$" + key : "local",
      models: models.map(id => ({
        id, name: id, type: "chat", input: ["text"], reasoning: false,
        cost: { input: 0, output: 0, cacheRead: 0, cacheWrite: 0 },
        contextWindow: windowFor(provider, id) ?? 128000, maxTokens: 8192
      }))
    })
  }

  // 仅调整当前 Pi 进程的模型对象，不改写用户的 models.json 或重新注册内置供应商。
  function applyWindow(model) {
    if (!model) return
    const size = windowFor(model.provider, model.id)
    if (size) model.contextWindow = size
  }
  pi.on("session_start", (_, ctx) => {
    ctx.modelRegistry.getAvailable().forEach(applyWindow)
    applyWindow(ctx.model)
    ctx.ui.setStatus("pilite-approval", "ready")
  })
  pi.on("model_select", event => applyWindow(event.model))
  pi.on("tool_call", async (event, ctx) => {
    if (["read", "ls", "grep", "find"].includes(event.toolName)) return
    const target = event.input.command ?? event.input.path ?? ""
    if (ctx.hasUI && await ctx.ui.confirm("允许执行 " + event.toolName + "？", ctx.cwd + "\n" + target)) return
    return { block: true, reason: "未获用户授权" }
  })
}
