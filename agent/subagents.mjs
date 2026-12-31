import { randomUUID } from "node:crypto"
import { Agent } from "@earendil-works/pi-agent-core"
import { clampThinkingLevel } from "@earendil-works/pi-ai/compat"
import { attachJsonlLineReader } from "./node_modules/@earendil-works/pi-coding-agent/dist/modes/rpc/jsonl.js"

// Each RPC process owns one scheduler. Stop messages share stdin with Pi; an
// unmatched extension_ui_response is ignored by Pi's own request dispatcher.
export function agentTool(config, parent, modelRuntime) {
  const roles = new Map(config.Roles.filter(r => r.Enabled).map(r => [r.Id, r]))
  if (!roles.size) return
  const limit = config.Limit
  if (!Number.isInteger(limit) || limit < 1 || limit > 10) throw Error("Invalid subagent limit")
  const jobs = new Map(), waiting = []
  let running = 0, detach
  function drain() {
    while (running < limit && waiting.length) {
      const job = waiting.shift()
      if (!job.signal.aborted) { running++; job.resolve() }
    }
  }
  async function acquire(signal) {
    signal.throwIfAborted()
    await new Promise((resolve, reject) => {
      const job = { signal, resolve: () => { signal.removeEventListener("abort", cancel); resolve() } }
      const cancel = () => { waiting.splice(waiting.indexOf(job), 1); reject(signal.reason) }
      signal.addEventListener("abort", cancel, { once: true })
      waiting.push(job)
      drain()
    })
  }
  function control(line) {
    if (!line.includes("pilite-stop:")) return
    let packet
    try { packet = JSON.parse(line) } catch { return }
    if (packet?.type === "extension_ui_response" && typeof packet.id === "string" && packet.id.startsWith("pilite-stop:"))
      jobs.get(packet.id.slice(12))?.abort()
  }
  return {
    name: "Agent", label: "子代理",
    description: "Delegate an independent task to an isolated subagent. Provide all needed context. Issue multiple Agent calls in the same turn for independent parallel tasks. Avoid overlapping writes. Summarize their results for the user.\n" +
      [...roles.values()].map(r => `${r.Id}: ${r.Description}`).join("\n"),
    parameters: { type: "object", properties: {
      agent: { type: "string", enum: [...roles.keys()] }, task: { type: "string", minLength: 1, maxLength: 16000 }
    }, required: ["agent", "task"], additionalProperties: false },
    async execute(id, { agent, task }, outer, update, ctx) {
      const role = roles.get(agent)
      if (!role || !task.trim() || jobs.has(id)) throw Error("无效或重复的子代理任务")
      const controller = new AbortController()
      const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(900000), ...(outer ? [outer] : [])])
      jobs.set(id, controller)
      detach ??= attachJsonlLineReader(process.stdin, control)
      let acquired = false, tokens = 0, turns = 0, toolCount = 0, child
      const trace = []
      const report = status => update?.({ content: [], details: { status, tokens, toolCount, trace: trace.slice(-12) } })
      const abort = () => child?.abort()
      try {
        if (running >= limit) report("排队中")
        await acquire(signal)
        acquired = true
        signal.throwIfAborted()
        const main = parent()
        if (role.Model && config.DisabledModels?.includes(role.Model)) throw Error(`子代理模型已禁用：${role.Model}`)
        const model = role.Model ? modelRuntime.getAvailableSnapshot().find(m => `${m.provider}/${m.id}` === role.Model) : main.state.model
        if (!model) throw Error(`子代理模型不可用：${role.Model}`)
        const read = ["read", "ls", "find", "grep"]
        const allowed = ["explore", "plan"].includes(agent) ? read : [...read, "write", "edit", "bash", "powershell", "web_search", "web_fetch"]
        // Only the intersection of the actual parent tools and the role's list.
        // Agent itself is never forwarded. Keep the parent's approval hooks.
        const tools = main.state.tools.filter(t => allowed.includes(t.name) && role.Tools.includes(t.name === "powershell" ? "bash" : t.name))
        if (typeof main.beforeToolCall !== "function") throw Error("子代理审批不可用")
        child = new Agent({
          initialState: { model, tools, messages: [], thinkingLevel: clampThinkingLevel(model, role.Effort || main.state.thinkingLevel),
            systemPrompt: `You are ${agent}, an isolated PiLite subagent. Work only on the assigned task, then report results to the parent. Working directory: ${ctx.cwd}\n${role.Prompt}` },
          sessionId: randomUUID(), streamFn: main.streamFunction, convertToLlm: main.convertToLlm,
          beforeToolCall: async (call, childSignal) => {
            signal.throwIfAborted()
            const result = await main.beforeToolCall(call, childSignal)
            signal.throwIfAborted()
            return result
          }, afterToolCall: main.afterToolCall
        })
        signal.addEventListener("abort", abort, { once: true })
        child.subscribe(event => {
          if (event.type === "tool_execution_start") {
            toolCount++
            const args = event.args
            trace.push(`${event.toolName} ${args.path ?? args.pattern ?? args.command ?? args.query ?? ""}`.slice(0, 160))
            report(event.toolName)
          } else if (event.type === "message_end" && event.message.role === "assistant") {
            tokens += event.message.usage?.totalTokens ?? 0
            if (++turns >= 32 && event.message.stopReason === "toolUse") controller.abort(Error("超过 32 轮上限"))
            report("处理中")
          }
        })
        report("运行中")
        await child.prompt(task)
        signal.throwIfAborted()
        const last = child.state.messages.at(-1)
        if (last?.role !== "assistant" || ["error", "aborted"].includes(last.stopReason))
          throw Error(last?.errorMessage || child.state.error || "子代理未返回结果")
        const text = last.content.filter(p => p.type === "text").map(p => p.text).join("\n")
        if (!text) throw Error("子代理返回空结果")
        const summary = `${role.Name} · ${model.id} · ${toolCount} tools · ${tokens} tokens`
        return { content: [{ type: "text", text: `${summary}\n${text.slice(0, 24000)}${text.length > 24000 ? "…[已截断]" : ""}` }],
          details: { tokens, toolCount, trace: trace.slice(-32) } }
      } catch (error) {
        if (signal.aborted) throw Error(signal.reason?.name === "TimeoutError" ? "子代理超时" : signal.reason?.name === "AbortError" ? "子代理已停止" : signal.reason.message)
        throw error
      } finally {
        signal.removeEventListener("abort", abort)
        jobs.delete(id)
        if (!jobs.size) { detach(); detach = undefined }
        if (acquired) { running--; drain() }
      }
    }
  }
}
