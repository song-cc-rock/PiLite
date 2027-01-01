import { spawn } from 'node:child_process'
import { fileURLToPath } from 'node:url'

// Independent outputs: type checking writes nothing, Vite only owns dist/web,
// and runtime preparation only owns dist/runtime. Wait for *all* child exits.
function run(script, ...args) {
  const file = fileURLToPath(new URL(script, import.meta.url))
  const child = spawn(process.execPath, [file, ...args], { stdio: 'inherit' })
  child.on('exit', code => { if (code !== 0) process.exitCode = code || 1 })
}
run('../node_modules/typescript/bin/tsc', '--noEmit')
run('../node_modules/vite/bin/vite.js', 'build')
if (process.argv.includes('--runtime')) run('./prepare-runtime.mjs')
