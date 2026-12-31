// Node 24. Real device-code requests; never open a browser, submit codes or log child output.
import { spawn } from 'node:child_process'
import { once } from 'node:events'
import { mkdtempSync, rmSync } from 'node:fs'
import { test, expect } from 'vitest'
import { loginAddress, providerModels } from '../src/settingsModels'
import { createServer } from 'node:net'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { createInterface } from 'node:readline'

const ids = ['openai', 'anthropic', 'github-copilot', 'kimi-coding']
const runtime = process.env.PILITE_TEST_RUNTIME || join(import.meta.dirname, '../src-tauri/runtime')
const executable = join(runtime, process.platform === 'win32' ? 'node.exe' : 'node')

function run(dir, script, arg, onLine) {
  const child = spawn(executable, [join(runtime, script), arg], {
    cwd: dir,
    stdio: ['pipe', 'pipe', 'ignore'],
    env: {
      SystemRoot: process.env.SystemRoot,
      NODE_USE_ENV_PROXY: process.env.NODE_USE_ENV_PROXY,
      HTTPS_PROXY: process.env.HTTPS_PROXY,
      HTTP_PROXY: process.env.HTTP_PROXY,
      NO_PROXY: 'localhost,127.0.0.1,::1',
      HOME: dir,
      USERPROFILE: dir,
      APPDATA: dir,
      LOCALAPPDATA: dir,
      TEMP: dir,
      TMP: dir,
      TMPDIR: dir,
      PI_CODING_AGENT_DIR: join(dir, 'agent'),
      PI_OAUTH_CALLBACK_HOST: '127.0.0.1',
      PILITE_CATALOG: join(dir, 'catalog.json'),
    },
  })
  const done = once(child, 'close')
  const timer = setTimeout(() => {
    console.log('startup timeout; closing input')
    child.stdin.end()
  }, 30000)
  const hardStop = setTimeout(() => child.kill(), 35000)
  child.stdin.on('error', () => {})
  const lines = createInterface({ input: child.stdout })
  lines.on('line', (line) => {
    try {
      onLine(JSON.parse(line), child)
    } catch {
      console.error('invalid step or output')
      child.kill()
    }
  })
  return done
    .then(([exit]) => exit)
    .finally(() => {
      clearTimeout(timer)
      clearTimeout(hardStop)
    })
}
async function bind(port) {
  const server = createServer((socket) => socket.destroy())
  server.listen(port, '127.0.0.1')
  await once(server, 'listening')
  return server
}
async function check(id, mode) {
  const blocked = mode === 'blocked'
  const dir = mkdtempSync(join(tmpdir(), 'pilite-oauth-'))
  let guard,
    port,
    started = false,
    manual = false,
    catalog
  try {
    guard = blocked ? await bind(1455) : undefined
    const exit = await run(dir, 'login.mjs', id, (step, child) => {
      if (step.type === 'manual_code') {
        manual = true
        return
      }
      const address = new URL(loginAddress(id, step))
      if (step.type === 'auth_url') {
        port = Number(new URL(address.searchParams.get('redirect_uri')).port)
        if (!port) throw Error()
      } else if (!step.code) throw Error()
      started = true
      if (mode === 'kill') child.kill()
      else child.stdin.end()
    })
    if (port) (await bind(port)).close()
    const args = JSON.stringify([ids, ids.map((key) => [key, 'oauth']), false])
    const status = await run(dir, 'catalog.mjs', args, (result) => {
      catalog = result
    })
    const clean =
      status === 0 &&
      !catalog?.ImportFailed &&
      !Object.keys(catalog.Auth).length &&
      !catalog.Available.length &&
      ids.every((key) => !providerModels({ id: key, api: 'oauth' }, catalog).length)
    const builtins = providerModels({ id, api: 'api_key' }, catalog).length
    console.log(id, mode, { started, manual, exit, clean, builtins })
    const expected = mode === 'kill' ? null : 2
    expect(clean).toBe(true)
    expect(builtins).toBeGreaterThan(0)
    expect(started).toBe(!blocked)
    expect(exit).toBe(blocked ? 1 : expected)
  } finally {
    guard?.close()
    rmSync(dir, { recursive: true, force: true, maxRetries: 3 })
  }
}
for (const [id, mode] of [...ids.map((id) => [id, 'cancel']), ['openai', 'kill'], ['openai', 'blocked']]) {
  const enabled = process.env.PILITE_LIVE_OAUTH
  test.runIf(enabled === 'all' || enabled === id)(`G03 ${id} ${mode}`, () => check(id, mode), 80000)
}
