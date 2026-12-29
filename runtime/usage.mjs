const endpoints = {
  deepseek: "https://api.deepseek.com/user/balance",
  openrouter: "https://openrouter.ai/api/v1/key",
  "minimax-cn": "https://api.minimaxi.com",
  "kimi-coding": "https://api.kimi.com/coding/v1/usages"
}

// 只输出固定标签和数值，不透传服务端文本、账号或错误信息。
function normalize(id, data) {
  const rows = []
  const add = (Label, Value) => rows.push({ Label, Value })
  const numeric = x => Number.isFinite(x) || (typeof x === "string" && /^-?\d{1,20}(?:\.\d{1,20})?$/.test(x))
  const count = x => numeric(x) && Number.isSafeInteger(+x) && +x >= 0
  const money = (label, amount, unit) => { if (numeric(amount)) add(label, unit + " " + amount) }
  if (id === "deepseek") {
    for (const row of data.balance_infos) {
      if (!["CNY", "USD"].includes(row.currency)) continue
      money("余额", row.total_balance, row.currency)
      money("赠送余额", row.granted_balance, row.currency)
      money("充值余额", row.topped_up_balance, row.currency)
    }
  } else if (id === "openrouter") {
    const key = data.data
    money("剩余额度", key.limit_remaining, "USD")
    money("今日用量", key.usage_daily, "USD")
    money("本周用量", key.usage_weekly, "USD")
    money("本月用量", key.usage_monthly, "USD")
    money("累计用量", key.usage, "USD")
  } else if (id === "minimax-cn") {
    if (data.base_resp && data.base_resp.status_code !== 0) throw Error()
    money("余额", data.available_amount, "CNY")
    for (const row of data.model_remains ?? []) {
      for (const [label, field] of [["当前周期剩余", "current_interval"], ["本周剩余", "current_weekly"]]) {
        const percent = row[field + "_remaining_percent"]
        const left = row[field + "_usage_count"]
        const total = row[field + "_total_count"]
        if (row[field + "_status"] === 3) add(label, "∞")
        else if (numeric(percent) && percent >= 0 && percent <= 100) add(label, percent + "%")
        else if (count(left) && count(total) && +left <= +total) add(label, left + " / " + total)
      }
    }
  } else if (id === "kimi-coding") {
    const quota = (label, detail) => {
      if (!count(detail?.limit)) return
      const left = detail.remaining ?? (count(detail.used) ? Math.max(0, detail.limit - detail.used) : null)
      if (count(left)) add(label, left + " / " + detail.limit)
    }
    quota("剩余额度", data.usage)
    for (const item of data.limits ?? []) quota("当前周期剩余", item.detail)
    if (count(data.parallel?.limit)) add("并发上限", String(data.parallel.limit))
  }
  if (!rows.length) throw Error()
  return rows
}

export async function queryUsage(id, method, key, runtime, request = fetch) {
  if (!Object.hasOwn(endpoints, id)) throw Error()
  let url = endpoints[id]
  const origin = new URL(url).origin
  if (new URL(runtime.getProvider(id).baseUrl).origin !== origin) throw Error()
  const signal = AbortSignal.timeout(15000)
  let authorization
  if (method === "api_key" && key?.trim()) {
    authorization = "Bearer " + key
    if (id === "minimax-cn") url += key.startsWith("sk-api-") ? "/account/query_balance" : "/v1/token_plan/remains"
  } else if (method === "oauth" && id === "kimi-coding") {
    const result = await runtime.getAuth(id, { signal })
    if (result?.source !== "OAuth" || (result.auth.baseUrl && new URL(result.auth.baseUrl).origin !== origin)) throw Error()
    authorization = new Headers(result.auth.headers).get("authorization")
    if (!/^Bearer \S+$/i.test(authorization)) throw Error()
  } else throw Error()

  const response = await request(url, { headers: { authorization }, redirect: "error", signal })
  if (!response.ok) throw Error()
  let size = 0
  const chunks = []
  for await (const chunk of response.body) {
    if ((size += chunk.length) > 65536) throw Error()
    chunks.push(chunk)
  }
  return normalize(id, JSON.parse(Buffer.concat(chunks).toString()))
}

if (import.meta.main) {
  const [id, method] = process.argv.slice(2)
  const key = process.env.PILITE_USAGE_KEY
  delete process.env.PILITE_USAGE_KEY
  try {
    // SDK 刷新 Kimi 凭据前排除自定义 OAuth 服务地址。
    if (method === "oauth" && [process.env.KIMI_CODE_OAUTH_HOST, process.env.KIMI_OAUTH_HOST]
      .some(host => host && new URL(host).origin !== "https://auth.kimi.com")) throw Error()
    const { ModelRuntime } = await import("./node_modules/@earendil-works/pi-coding-agent/dist/core/model-runtime.js")
    const { SettingsManager } = await import("./node_modules/@earendil-works/pi-coding-agent/dist/core/settings-manager.js")
    const { applyHttpProxySettings, configureHttpDispatcher } = await import("./node_modules/@earendil-works/pi-coding-agent/dist/core/http-dispatcher.js")
    const settings = SettingsManager.create(process.cwd(), undefined, { projectTrusted: false })
    if (!process.env.PILITE_PROXY) applyHttpProxySettings(settings.getGlobalSettings().httpProxy)
    configureHttpDispatcher(settings.getHttpIdleTimeoutMs())
    const runtime = await ModelRuntime.create({ modelsPath: null, refreshOnCreate: false })
    process.stdout.write(JSON.stringify(await queryUsage(id, method, key, runtime)))
  } catch {
    process.exitCode = 1
  }
}
