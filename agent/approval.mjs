import { lstat, readdir } from "node:fs/promises"
import { join, resolve, sep } from "node:path"
import { detectCacheMiss } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/cache-stats.js"
import { readCandidates } from "./node_modules/@earendil-works/pi-coding-agent/dist/core/tools/path-utils.js"

// 审批档位仅属于当前 Pi 进程，不能让子命令继承。
const mode = process.env.PILITE_APPROVAL
delete process.env.PILITE_APPROVAL

const gitOptions = new Map([
  ["status", /^(?:-s|-b|-sb|-bs|--short|--branch|--porcelain(?:=v[12])?)$/],
  ["diff", /^(?:HEAD|--(?:cached|staged|stat|shortstat|numstat|name-only|name-status|check))$/],
  ["remote", /^(?:-v|--verbose)$/],
  ["log", /^(?:-[1-9]\d{0,2}|--(?:oneline|stat|name-only|name-status|graph|decorate))$/]
])

// 不尝试解析完整的 Shell 语法。仅允许简单命令串，每条命令的参数和文件都要通过检查。
async function readOnlyGit(command, cwd) {
  if (typeof command !== "string") return false
  for (const part of command.split(/;|&&/)) {
    if (/[^\p{L}\p{N}_.=/ \t-]/u.test(part)) return false
    const [exe, subcommand, ...args] = part.trim().split(/[ \t]+/)
    const allowed = gitOptions.get(subcommand)
    if (exe !== "git" || !allowed) return false
    const separator = args.indexOf("--")
    if (separator !== -1) {
      if (subcommand === "remote" || separator === args.length - 1) return false
      for (const path of args.splice(separator).slice(1)) {
        if (/^[/-]/.test(path) || !await projectRead({ toolName: "read", input: { path } }, cwd)) return false
      }
    }
    if (!args.every(arg => allowed.test(arg))) return false
  }
  return true
}

// Pi 会尝试多种文件名拼写。只自动批准目标唯一的普通源码、文档和非递归目录列表。
async function projectRead({ toolName, input }, cwd) {
  if (toolName !== "read" && toolName !== "ls") return false
  try {
    const path = input.path ?? "."
    if (path.split(/[\\/]/).includes("..") || /^(?:~|file:|[\\/]{2})/i.test(path)) return false
    const [first, alternative] = readCandidates(path, cwd)
    const root = resolve(cwd), target = first.absolutePath
    if (alternative || (target !== root && !target.startsWith(root + sep))) return false
    if (toolName === "read" && !/\.(cs|xaml|java|kt|go|rs|py|[cm]?[jt]sx?|vue|html|css|scss|c|cpp|h|hpp|md|txt)$/i.test(target)) return false
    let current = root, info = await lstat(root)
    for (const part of target.slice(root.length + 1).split(sep).filter(Boolean)) {
      if (!info.isDirectory() || /^\./.test(part) || /[:~\x00-\x1f]|[. ]$/.test(part)) return false
      current = join(current, part)
      info = await lstat(current)
    }
    if (toolName === "read") return info.isFile() && info.nlink === 1
    // Pi 的 ls 会对每个子项调用 stat，含链接的目录交给用户判断。
    return info.isDirectory() && !(await readdir(current, { withFileTypes: true })).some(item => item.isSymbolicLink())
  } catch {
    return false
  }
}

export default function (pi, cacheMiss = false, providers = []) {
  const windows = JSON.parse(process.env.PILITE_WINDOWS || "{}")
  const windowFor = (provider, id) => {
    const value = windows[provider + "/" + id]
    return Number.isSafeInteger(value) && value > 0 ? value : undefined
  }
  for (const { id, name, api, baseUrl, key, headers, models } of providers) {
    if (["api_key", "oauth", "pi"].includes(api)) continue
    const provider = id ?? "pilite"
    // Pi 的配置语法会展开环境变量并执行以 ! 开头的命令，手填请求头只按字面量发送。
    const literal = value => value.replaceAll("$", () => "$$").replace(/^!/, () => "$!")
    pi.registerProvider(provider, {
      name, api, baseUrl, apiKey: key ? "$" + key : "local",
      headers: headers ? Object.fromEntries(Object.entries(JSON.parse(headers)).map(([k, v]) => [k, literal(v)])) : undefined,
      models: models.map(id => ({
        id, name: id, type: "chat", input: ["text", "image"], reasoning: false,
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
  if (cacheMiss) pi.on("message_end", ({ message }, ctx) => {
    if (message.role !== "assistant" || ["aborted", "error"].includes(message.stopReason)) return
    const miss = detectCacheMiss(ctx.sessionManager.getEntries(), message, {
      getModel: (provider, id) => ctx.modelRegistry.find(provider, id)
    })
    if (miss && (miss.missedTokens >= 20000 || miss.missedCost >= 0.1))
      ctx.ui.setStatus("pilite-cache-miss", `缓存未命中，约 ${miss.missedTokens} 个输入令牌未复用。`)
  })
  pi.on("tool_call", async (event, ctx) => {
    const { toolName, input } = event
    const shell = toolName === "bash" || toolName === "powershell"
    if (mode === "full" || mode === "auto" && await (shell ? readOnlyGit(input.command, ctx.cwd) : projectRead(event, ctx.cwd))) return
    let target = shell ? input.command : input.path ?? "."
    if (!shell && !["read", "ls", "grep", "find", "edit", "write"].includes(toolName)) target = JSON.stringify(input, null, 2)
    if (toolName === "Agent") target = `${input.agent} · ${input.task}`
    if (toolName === "web_search") target = "FreeSerp · " + input.query
    if (toolName === "web_fetch") target = input.url
    if (toolName === "grep" || toolName === "find") target += "\n" + input.pattern
    if (ctx.hasUI && await ctx.ui.confirm("允许执行 " + event.toolName + "？", ctx.cwd + "\n" + target)) return
    return { block: true, reason: "未获用户授权" }
  })
}
