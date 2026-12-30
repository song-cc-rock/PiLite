import assert from "node:assert/strict"
import { existsSync, globSync } from "node:fs"
import { createRequire } from "node:module"
import { join, resolve } from "node:path"
import { pathToFileURL } from "node:url"

// 用干净安装目录中的 Node 运行，参数为 app 目录，避免开发依赖掩盖漏包。
const runtime = resolve(process.argv[2], "runtime")
const modules = join(runtime, "node_modules")
const require = createRequire(join(runtime, "session.mjs"))
for (const name of ["@esbuild", ".packed", "@earendil-works/pi-coding-agent/dist/bundle"])
  assert(!existsSync(join(modules, name)), name)

// 逐一加载延迟导入的模型接口，再验证插件使用的 CommonJS 入口。无需密钥或网络。
const ai = join(modules, "@earendil-works/pi-ai/dist")
const files = globSync("{api,providers}/**/*.js", { cwd: ai })
assert(files.length > 0)
for (const file of files) await import(pathToFileURL(join(ai, file)))
for (const name of ["openai", "@anthropic-ai/sdk", "@google/genai", "typebox", "typebox/compile", "typebox/value"])
  assert(require(name), name)
console.log("安装包模型依赖验证通过")
