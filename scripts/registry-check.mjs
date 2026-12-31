// Opt-in public npm integration, using the installed runtime's Node. The fixture contains
// declarative skills/prompts only. Do not import or execute any downloaded plugin resources.
import assert from 'node:assert/strict'
import { execFile } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { mkdirSync, mkdtempSync, rmSync, writeFileSync, readFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { pathToFileURL } from 'node:url'
import { promisify } from 'node:util'

const runtime = dirname(process.execPath)
const script = join(runtime, 'plugins.mjs')
const { activePlugins } = await import(pathToFileURL(script).href)
const name = 'incitaciones'
const pins = {
  '0.14.0': 'sha512-bFgc2B+CSsDYEd/Lxud4vohb62mh3zgDtCkPYV/TwYu8sbgvOBDThUUKdDvGAbo280UYmxYbKC11p+bFhVa9uw==',
  '0.14.1': 'sha512-d0Bb2/4mIOMRI03fM77ERBKvjmud5iNf0mIn+z2Hvj09dL0yKr9Oi8Ga0U2WrLVIT2pDlbM5/8slGWFHv3aLfw==',
}
const dir = mkdtempSync(join(tmpdir(), 'PiLite registry QA '))
const index = join(dir, 'plugins.json')
const save = (items) => writeFileSync(index, JSON.stringify(items))
const load = () => activePlugins(index, dir)
const windows = process.platform === 'win32'
try {
  const env = {
    ...(windows ? { SystemRoot: process.env.SystemRoot, ComSpec: process.env.ComSpec } : {}),
    PATH: windows ? join(process.env.SystemRoot, 'System32') : dir,
    HOME: dir,
    USERPROFILE: dir,
    APPDATA: dir,
    LOCALAPPDATA: dir,
    TEMP: dir,
    TMP: dir,
    TMPDIR: dir,
    PI_CODING_AGENT_DIR: dir,
    PI_OFFLINE: '1',
    npm_config_registry: 'https://registry.npmjs.org/',
    npm_config_cache: join(dir, 'cache'),
    npm_config_fetch_retries: '1',
    npm_config_update_notifier: 'false',
  }
  for (const [version, integrity] of Object.entries(pins)) {
    const Id = randomUUID().replaceAll('-', '')
    const cwd = join(dir, Id)
    mkdirSync(cwd)
    const { stdout } = await promisify(execFile)(process.execPath, [script, `npm:${name}@${version}`], {
      cwd,
      env,
      timeout: 90000,
    })
    const plugin = JSON.parse(stdout)
    assert.equal(plugin.Name, name)
    assert.equal(plugin.Version, version)
    const lock = JSON.parse(readFileSync(join(cwd, 'npm', 'package-lock.json'), 'utf8'))
    assert.equal(lock.packages['node_modules/' + name].integrity, integrity)
    assert.deepEqual(plugin.Extensions, [])
    assert(plugin.Skills.length && plugin.Prompts.length)
    save([{ ...plugin, Id, Enabled: true }])
    assert.deepEqual(
      load().map((p) => p.Version),
      [version],
    )
    console.log(
      'Verified pinned package, integrity and active version:',
      name,
      version,
      plugin.Skills.length,
      plugin.Prompts.length,
    )
  }
  save([{ ...load()[0], Enabled: false }])
  assert.deepEqual(load(), [])
  save([])
  assert.deepEqual(load(), [])
  console.log('PASS: disabled and removed from isolated allowlist')
} finally {
  rmSync(dir, { recursive: true, force: true, maxRetries: 5 })
}
