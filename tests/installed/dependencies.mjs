import assert from "node:assert/strict"
import { existsSync, globSync } from "node:fs"
import { createRequire } from "node:module"
import { join, resolve } from "node:path"
import { pathToFileURL } from "node:url"

// 从包内 Node 定位运行时；不要从开发目录加载依赖。
const runtime = resolve(process.execPath, "..")
assert(existsSync(join(runtime, "session.mjs")), "请使用安装包内的 Node 运行")
const modules = join(runtime, "node_modules")
const devFiles = globSync("**/*.{d.ts,d.mts,d.cts,js.map,mjs.map,cjs.map,ts.map,mts.map,cts.map,tsbuildinfo}", { cwd: modules })
assert.deepEqual(devFiles, [], "安装包中不应包含类型声明、源码映射或编译缓存")
const require = createRequire(join(runtime, "session.mjs"))
assert(existsSync(join(runtime, "npm-cli/bin/npm-cli.js")))
const agent = join(modules, "@earendil-works/pi-coding-agent")
const pkg = require(join(agent, 'package.json'))
for (const file of [pkg.bin.pi, pkg.exports['./rpc-entry'].import, 'docs/extensions.md', 'README.md'])
  assert(existsSync(join(agent, file)), file)
assert((await import(pathToFileURL(join(agent, pkg.exports['.'].import)).href)).createAgentSession)
const native = globSync('**/*.node', { cwd: join(modules, '@earendil-works/pi-tui/native') })
assert(native.length && native.every(file => file.includes(`${process.platform}-${process.arch}`)), native.join(', '))

// 逐一加载延迟导入的模型接口，再验证插件使用的 CommonJS 入口。无需密钥或网络。
const ai = join(modules, "@earendil-works/pi-ai/dist")
const files = globSync("{api,providers}/**/*.js", { cwd: ai })
assert(files.length > 0)
for (const file of files) await import(pathToFileURL(join(ai, file)))
for (const name of ["openai", "@anthropic-ai/sdk", "@google/genai", "typebox", "typebox/compile", "typebox/value"])
  assert(require(name), name)
console.log("安装包模型依赖验证通过")
