// Run using the packaged Node. No external registry, global npm, real profile or real plugin code.
import { strict as assert } from 'node:assert'
import { execFile } from 'node:child_process'
import { createHash } from 'node:crypto'
import { once } from 'node:events'
import { existsSync, mkdirSync, mkdtempSync, readFileSync, realpathSync, rmSync, writeFileSync } from 'node:fs'
import { createServer } from 'node:http'
import { createRequire } from 'node:module'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { pathToFileURL } from 'node:url'
import { promisify } from 'node:util'

await import('./dependencies.mjs')
const runtime = dirname(process.execPath)
const cli = join(runtime, 'npm-cli/bin/npm-cli.js')
const tar = createRequire(cli)('tar')
const { activePlugins, pluginTools } = await import(pathToFileURL(join(runtime, 'plugins.mjs')).href)
const dir = mkdtempSync(join(tmpdir(), 'PiLite QA '))
const slot = join(dir, '1'.repeat(32))
const project = join(dir, '中文 project')
const folder = join(dir, 'package')
const index = join(dir, 'plugins.json')
const server = createServer()
try {
  for (const path of [slot, project, join(folder, 'skills', 'fixture')]) mkdirSync(path, { recursive: true })
  const meta = {
    name: 'pilite-qa-fixture',
    version: '1.0.0',
    pi: { extensions: ['./index.js'], skills: ['./skills'] },
    scripts: { postinstall: 'node -e "process.exit(51)"' },
  }
  writeFileSync(join(folder, 'package.json'), JSON.stringify(meta))
  writeFileSync(join(folder, 'index.js'), `throw Error('Gallery must not execute plugin code')`)
  writeFileSync(
    join(folder, 'skills/fixture/SKILL.md'),
    '---\nname: fixture\ndescription: test only\n---\nFixture\n',
  )
  const archive = join(dir, 'fixture.tgz')
  await tar.c({ file: archive, cwd: dir, gzip: true }, ['package'])
  const bytes = readFileSync(archive)
  server.listen(0, '127.0.0.1')
  await once(server, 'listening')
  const registry = `http://127.0.0.1:${server.address().port}/`
  let downloaded = false
  server.on('request', (req, res) => {
    if (req.url === '/fixture.tgz') {
      downloaded = true
      res.writeHead(200, { 'Content-Type': 'application/octet-stream' })
      return res.end(bytes)
    }
    if (req.url !== '/' + meta.name) {
      res.writeHead(404)
      return res.end()
    }
    res.writeHead(200, { 'Content-Type': 'application/json' })
    const dist = {
      tarball: registry + 'fixture.tgz',
      integrity: 'sha512-' + createHash('sha512').update(bytes).digest('base64'),
    }
    res.end(
      JSON.stringify({
        name: meta.name,
        'dist-tags': { latest: meta.version },
        versions: { [meta.version]: { ...meta, dist } },
      }),
    )
  })
  const windows = process.platform === 'win32'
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
    npm_config_registry: registry,
    npm_config_cache: join(dir, 'cache'),
    npm_config_fetch_retries: '0',
    npm_config_update_notifier: 'false',
  }
  // Both public entry points must still start without the redundant bundled CLI.
  const pi = join(runtime, 'node_modules/@earendil-works/pi-coding-agent')
  const pkg = JSON.parse(readFileSync(join(pi, 'package.json'), 'utf8'))
  for (const file of [pkg.bin.pi, pkg.exports['./rpc-entry'].import]) {
    const { stdout } = await promisify(execFile)(process.execPath, [join(pi, file), '--version'], {
      cwd: dir, env, timeout: 15000,
    })
    assert.equal(stdout.trim(), pkg.version, file)
  }
  const install = async (source) =>
    JSON.parse(
      (
        await promisify(execFile)(process.execPath, [join(runtime, 'plugins.mjs'), source], {
          cwd: slot,
          env,
          timeout: 45000,
        })
      ).stdout,
    )
  await assert.rejects(install('relative/package'), /Expected npm/)
  const local = await install(folder)
  assert.equal(local.Name, meta.name)
  assert.equal(local.Skills.length, 1)
  const installed = await install(`npm:${meta.name}@${meta.version}`)
  assert(downloaded)
  assert.equal(installed.Version, meta.version)
  assert.equal(installed.Name, meta.name)
  assert.equal(realpathSync(installed.Root), join(realpathSync(slot), 'npm', 'node_modules', meta.name))
  assert.equal(installed.Extensions.length, 1)
  assert(existsSync(installed.Extensions[0]))
  const global = { ...installed, Enabled: true, Id: '1'.repeat(32) }
  const scoped = { ...global, Project: project, Enabled: false }
  const save = (...items) => writeFileSync(index, JSON.stringify(items))
  save(global, scoped)
  assert.deepEqual(activePlugins(index, project), [])
  assert.deepEqual(activePlugins(index, dir), [global])
  save({ ...scoped, Enabled: true })
  assert.equal(activePlugins(index, project).length, 1)
  assert.deepEqual(activePlugins(index, dir), [])
  const extension = {
    path: installed.Extensions[0],
    tools: new Map([
      ['read', {}],
      ['fixture_tool', {}],
    ]),
    commands: new Map([['qa', {}]]),
  }
  assert.deepEqual(pluginTools(index, [global], { extensions: [extension], errors: [] }, new Set(['read'])), [
    'fixture_tool',
  ])
  const report = JSON.parse(readFileSync(join(slot, 'status.json')))
  assert.deepEqual(report.Commands, ['qa'])
  assert.equal(report.Errors.length, 1)
  save()
  assert.deepEqual(activePlugins(index, project), [])
  console.log(
    'Plugin check passed: packaged npm, pinned loopback install, no lifecycle scripts, local skills and scope isolation',
  )
} finally {
  server.closeAllConnections()
  server.close()
  rmSync(dir, { recursive: true, force: true, maxRetries: 5 })
}
