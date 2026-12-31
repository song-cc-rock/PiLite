import assert from "node:assert/strict"
import { queryUsage } from "../src-tauri/agent/usage.mjs"

// SDK 和请求均使用替身，测试不读取本地凭据或访问网络。
const hosts = { deepseek: "api.deepseek.com", openrouter: "openrouter.ai", "minimax-cn": "api.minimaxi.com", "kimi-coding": "api.kimi.com" }
const runtime = {
  getProvider: id => ({ baseUrl: "https://" + hosts[id] + "/v1" }),
  getAuth: async () => ({ source: "OAuth", auth: { headers: { Authorization: "Bearer mock", extra: "private" } } })
}
async function check(id, path, payload, expected, key = "mock") {
  const rows = await queryUsage(id, key ? "api_key" : "oauth", key, runtime, async (url, options) => {
    assert.equal(url, "https://" + hosts[id] + path)
    assert.equal(options.redirect, "error")
    assert.deepEqual(options.headers, { authorization: "Bearer " + (key || "mock") })
    return Response.json({ ...payload, error: "private" })
  })
  assert.deepEqual(rows, expected.map(([Label, Value]) => ({ Label, Value })))
}
await check("deepseek", "/user/balance", { balance_infos: [
  { currency: "CNY", total_balance: "3.00", granted_balance: "private", topped_up_balance: "2.70" },
  { currency: "private", total_balance: 5 }
] }, [["余额", "CNY 3.00"], ["充值余额", "CNY 2.70"]])
await check("openrouter", "/api/v1/key", { data: { limit_remaining: 0, usage_daily: 0.002, label: "private" } },
  [["剩余额度", "USD 0"], ["今日用量", "USD 0.002"]])
await check("minimax-cn", "/account/query_balance", { available_amount: "0.20" }, [["余额", "CNY 0.20"]], "sk-api-mock")
await check("minimax-cn", "/v1/token_plan/remains", { model_remains: [{
  model_name: "private", current_interval_remaining_percent: 80, current_interval_usage_count: 20, current_weekly_status: 3
}, { current_interval_usage_count: 7, current_interval_total_count: 10 }] },
  [["当前周期剩余", "80%"], ["本周剩余", "∞"], ["当前周期剩余", "7 / 10"]])
for (const key of ["mock", null]) {
  await check("kimi-coding", "/coding/v1/usages", {
    usage: { limit: "100", remaining: "60" }, limits: [{ detail: { limit: "10", used: "1" } }], parallel: { limit: 3 }
  }, [["剩余额度", "60 / 100"], ["当前周期剩余", "9 / 10"], ["并发上限", "3"]], key)
}

let called = false
for (const [id, method, key, overrides] of [
  ["custom", "api_key", "mock"], ["constructor", "api_key", "mock"], ["deepseek", "oauth"], ["openrouter", "api_key", ""],
  ["deepseek", "api_key", "mock", { getProvider: () => ({ baseUrl: "https://api.deepseek.com.example" }) }],
  ["kimi-coding", "oauth", null, { getAuth: async () => ({ ...(await runtime.getAuth()), source: "KIMI_API_KEY" }) }],
  ["kimi-coding", "oauth", null, { getAuth: async () => ({
    source: "OAuth", auth: { baseUrl: "https://custom.example", headers: { authorization: "Bearer mock" } }
  }) }]
]) {
  await assert.rejects(queryUsage(id, method, key, { ...runtime, ...overrides }, () => { called = true }))
}
assert.equal(called, false)
for (const response of [new Response("", { status: 302 }), Response.json({}), Response.json({ data: { usage: 1 }, text: "x".repeat(65536) })]) {
  await assert.rejects(queryUsage("openrouter", "api_key", "mock", runtime, async () => response))
}
console.log("用量查询、凭据隔离、来源校验和异常响应测试通过")
