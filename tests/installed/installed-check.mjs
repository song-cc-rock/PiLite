// Disposable GitHub-hosted Windows runner only. Exercise the installed application
// and its real WebView2 -> Rust -> bundled Node bridge, not a Vite preview.
import { chromium } from 'playwright-core'
import { execFile, execFileSync, spawn } from 'node:child_process'
import { promisify } from 'node:util'
import { mkdirSync, mkdtempSync, readdirSync, existsSync, writeFileSync, readFileSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import assert from 'node:assert/strict'
import { createServer } from 'node:http'
import { once } from 'node:events'
if (
  process.env.GITHUB_ACTIONS !== 'true' ||
  process.env.RUNNER_ENVIRONMENT !== 'github-hosted' ||
  process.platform !== 'win32'
)
  throw Error('Requires a disposable hosted Windows runner')
const dir = mkdtempSync(join(process.env.RUNNER_TEMP, 'PiLite QA ')),
  exe = join(dir, 'client', 'pilite.exe')
const nsis = resolve('client/target/release/bundle/nsis'),
  installer = readdirSync(nsis).find((f) => f.endsWith('-setup.exe'))
const evidence = resolve('dist/qa')
mkdirSync(evidence, { recursive: true })
console.time('安装耗时')
execFileSync(join(nsis, installer), ['/S', '/D=' + join(dir, 'client')], {
  timeout: 120000,
  windowsVerbatimArguments: true,
})
assert(existsSync(exe), 'Installer did not create the app')
console.timeEnd('安装耗时')
for (const path of [exe, join(dir, 'client', 'runtime', 'node.exe')]) {
  const pe = readFileSync(path)
  assert.equal(pe.readUInt16LE(pe.readUInt32LE(0x3c) + 4), process.arch === 'arm64' ? 0xaa64 : 0x8664, path)
  if (path === exe) {
    // Desktop shortcuts and the taskbar both use icon resources from the installed executable.
    const ico = readFileSync('assets/icon.ico')
    for (let i = 0; i < ico.readUInt16LE(4); i++) {
      const entry = 6 + i * 16
      const offset = ico.readUInt32LE(entry + 12)
      const frame = ico.subarray(offset, offset + ico.readUInt32LE(entry + 8))
      assert(pe.includes(frame), `Installed PiLite is missing its ${ico[entry] || 256}px icon`)
    }
  }
}
if (process.argv.includes('--install-only')) {
  const runtime = join(dir, 'client', 'runtime')
  execFileSync(join(runtime, 'node.exe'), ['--check', join(runtime, 'session.mjs')])
  const app = spawn(exe, [], { cwd: dir, env: { ...process.env, PI_OFFLINE: '1' } })
  const sessions = join(dir, 'client', 'data', 'sessions')
  try {
    for (let i = 0; i < 60 && app.exitCode === null && !existsSync(sessions); i++) await delay(500)
    assert(existsSync(sessions), '安装后未完成初始化')
    await delay(1000)
    assert.equal(app.exitCode, null, '安装后进程意外退出')
    console.log('安装、架构和启动检查通过', process.arch)
  } finally {
    app.kill()
  }
  process.exit(0)
}
execFileSync(join(dir, 'client', 'runtime', 'node.exe'), [join(import.meta.dirname, 'plugin-check.mjs')], {
  timeout: 120000,
  stdio: 'inherit',
})
let requests = 0
const server = createServer((req, res) => {
  if (req.url === '/v1/chat/completions') requests++
  req.resume()
  res.writeHead(200, { 'Content-Type': 'text/event-stream' })
  for (const [delta, finish_reason] of [
    [{ role: 'assistant', content: 'PiLite QA ' }, null],
    [{ content: 'response' }, null],
    [{}, 'stop'],
  ]) {
    res.write(
      `data: ${JSON.stringify({ id: 'chatcmpl-qa', object: 'chat.completion.chunk', model: 'mock', created: 1, choices: [{ index: 0, delta, finish_reason }] })}\n\n`,
    )
  }
  res.end('data: [DONE]\n\n')
})
server.listen(0, '127.0.0.1')
await once(server, 'listening')
const legacy = join(process.env.APPDATA, 'com.songccrock.pilite.desktop')
const config = join(process.env.LOCALAPPDATA, 'PiLite', 'settings.json')
assert(!existsSync(config), '安装测试需要空配置目录')
execFileSync(
  'cargo',
  [
    'test',
    '--locked',
    '--release',
    '--features',
    'tauri/custom-protocol',
    '--manifest-path',
    'client/Cargo.toml',
    'secrets::provision_mock_provider',
    '--',
    '--exact',
    '--ignored',
  ],
  {
    env: { ...process.env, PILITE_QA_PORT: String(server.address().port) },
    stdio: 'inherit',
    timeout: 180000,
  },
)
const seeded = readFileSync(join(legacy, 'settings.json'))
// Use the disposable runner's default WebView profile: NSIS /R can relaunch
// via Explorer, which need not inherit the invoking process's environment.
// WebView2 does not reliably write DevToolsActivePort when launched by a host.
const probe = createServer()
probe.listen(0, '127.0.0.1')
await once(probe, 'listening')
const debugPort = probe.address().port
await new Promise((resolve) => probe.close(resolve))
// Capture only the installed process's window and WebView2 diagnostics on the disposable runner.
function diagnose() {
  execFileSync(
    'powershell.exe',
    [
      '-NoProfile',
      '-NonInteractive',
      '-File',
      join(import.meta.dirname, 'window-evidence.ps1'),
      String(child.pid),
      join(evidence, 'installed.png'),
    ],
    { stdio: 'inherit', timeout: 20000 },
  )
}
const child = spawn(exe, [], {
  cwd: dir,
  env: {
    ...process.env,
    PI_OFFLINE: '1',
    PI_CODING_AGENT_DIR: join(dir, 'agent'),
    WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: `--remote-debugging-port=${debugPort}`,
  },
  stdio: 'inherit',
})
let browser, page
try {
  const endpointUrl = `http://127.0.0.1:${debugPort}`
  let ready = false
  console.log('Waiting for installed WebView2 on', endpointUrl)
  for (let i = 0; i < 30 && !ready; i++) {
    assert.equal(child.exitCode, null, 'early app exit')
    try {
      const response = await fetch(`${endpointUrl}/json/version`, { signal: AbortSignal.timeout(1000) })
      ready = !!(await response.json()).webSocketDebuggerUrl
    } catch (error) {
      if (i % 30 === 0) console.log(error.message, error.cause?.code)
    }
    if (!ready) await delay(500)
  }
  if (!ready) {
    console.log('WebView2 CDP unavailable. Testing installed client via Windows UI Automation.')
    const result = await promisify(execFile)(
      'powershell.exe',
      [
        '-NoProfile',
        '-NonInteractive',
        '-File',
        join(import.meta.dirname, 'native-check.ps1'),
        String(child.pid),
        evidence,
      ],
      { timeout: 150000 },
    )
    console.log(result.stdout)
    assert(!readFileSync(config).equals(seeded), 'Settings were not saved')
    assert(requests > 0, 'No chat request received')
    console.log('Installed client: native settings save, mock chat and session switch passed')
  } else {
    browser = await chromium.connectOverCDP(endpointUrl, { timeout: 15000 })
    for (let i = 0; i < 100 && !page; i++) {
      page = browser
        .contexts()
        .flatMap((c) => c.pages())
        .find((p) => /^https?:\/\/tauri\.localhost/.test(p.url()))
      if (!page) await delay(250)
    }
    assert(page, 'No embedded frontend')
    page.setDefaultTimeout(25000)
    const failures = []
    page.on('pageerror', (e) => failures.push(e.message))
    const capture = async (name) =>
      page.screenshot({ path: join(evidence, `${name}.png`), animations: 'disabled' })
    await page.locator('.welcome').waitFor()
    await page.evaluate(() => document.fonts.ready.then(() => true))
    await capture('welcome')
    const dimensions = await page.evaluate(() =>
      ['.side', '.titlebar', '.side-head', '.ch-send'].map((selector) => {
        const { width, height } = document.querySelector(selector).getBoundingClientRect()
        return [width, height]
      }),
    )
    const metrics = await page.evaluate(() => ({
      width: innerWidth,
      height: innerHeight,
      dpi: 96 * devicePixelRatio,
    }))
    writeFileSync(
      join(evidence, 'webview-layout.json'),
      JSON.stringify({
        ...metrics,
        sidebar: dimensions[0][0],
        sendWidth: dimensions[3][0],
        sendHeight: dimensions[3][1],
      }),
    )
    assert.equal(dimensions[0][0], 286)
    assert.equal(dimensions[1][1], 28)
    assert.equal(dimensions[2][1], 36)
    assert.deepEqual(dimensions[3], [30, 30])
    await page.keyboard.press('Control+b')
    await page.locator('.side').waitFor({ state: 'hidden' })
    await page.keyboard.press('Control+k')
    await page.locator('.side-head input').waitFor()
    await page.keyboard.press('Escape')
    await page.locator('.side-head input').waitFor({ state: 'hidden' })
    await page.locator('.side footer button').first().click()
    await page.locator('.st-panel').waitFor()
    assert.equal(await page.getByRole('tab').count(), 8)
    await capture('settings')
    await page.getByRole('tab').last().click()
    await capture('about')
    await page.getByRole('tab').first().click()
    for (let i = 0; i < 5; i++) await page.locator('.st-categories button').nth(i).click()
    await page.locator('.st-primary').click()
    await page.locator('.st-panel').waitFor({ state: 'hidden' })
    const endpoint = `http://127.0.0.1:${server.address().port}/v1`
    await page.evaluate(async (endpoint) => {
      const { invoke } = window.__TAURI_INTERNALS__,
        settings = await invoke('read_settings')
      if (!settings.tools) throw Error('Settings failed to round-trip')
      settings.providers = [
        {
          id: 'qa-provider',
          name: 'QA',
          api: 'openai-completions',
          endpoint,
          models: ['mock'],
          apiKey: 'mock',
        },
      ]
      settings.defaultModel = 'qa-provider/mock'
      settings.systemProxy = false
      await invoke('save_settings', { settings })
    }, endpoint)
    await page.reload()
    await page.locator('.ch-model').filter({ hasText: /mock/i }).waitFor()
    await page.locator('.pilite-chat textarea').fill('Offline QA')
    await page.locator('.ch-send').click()
    await page.locator('.ch-md').filter({ hasText: 'PiLite QA response' }).waitFor()
    await capture('chat')
    await page.evaluate(async () => {
      const { invoke } = window.__TAURI_INTERNALS__
      const index = localStorage.getItem('sessions')
      const info = await invoke('cache_info', { clean: true })
      if (!index || index !== localStorage.getItem('sessions') || typeof info.webview !== 'number')
        throw Error('Cache cleanup must preserve the WebView2 session index')
    })
    await page.reload()
    await page.locator('.side-row.session').first().click()
    await page.locator('.ch-md').filter({ hasText: 'PiLite QA response' }).waitFor()
    const aligned = await page.locator('.chat-host:not([hidden])').evaluate((host) => {
      const messages = host.querySelector('.ch-messages')
      const composer = host.querySelector('.ch-compose')
      const check = () => {
        const a = messages.getBoundingClientRect(), b = composer.getBoundingClientRect()
        return Math.abs(a.left - b.left) < 1 && Math.abs(a.right - b.right) < 1
      }
      const before = check()
      const spacer = document.createElement('div')
      spacer.style.height = '200vh'
      messages.append(spacer)
      const scrolling = check()
      spacer.remove()
      return before && scrolling && check()
    })
    assert(aligned, 'Chat and composer edges must stay aligned with and without a scrollbar')
    assert.deepEqual(failures, [])
    assert(requests > 0, 'No chat request received')
    console.log('Installed client: startup, layout, encrypted settings, RPC, streaming and history passed')
  }
} catch (e) {
  if (e.stdout) console.error(e.stdout)
  try {
    diagnose()
  } catch (error) {
    console.warn(error.message)
  }
  if (page) {
    await page.screenshot({ path: join(evidence, 'failure.png'), timeout: 5000 }).catch(() => {})
    console.error(
      (
        await page
          .locator('body')
          .innerText({ timeout: 2000 })
          .catch(() => '')
      ).slice(0, 1200),
    )
  }
  throw e
} finally {
  if (browser) await browser.close().catch(() => {})
  if (child.exitCode === null && child.signalCode === null) {
    const exited = once(child, 'exit')
    if (child.kill()) await exited
  }
  server.closeAllConnections()
  server.close()
}

// 分别验证覆盖更新、取消清理和默认清理。
const saved = readFileSync(config)
assert(
  saved.subarray(0, 7).equals(Buffer.from('PiLite\x01')) && !saved.includes('qa-provider'),
  'Expected encrypted settings',
)
const installDir = join(dir, 'client')
const data = join(installDir, 'data')
const sessions = join(data, 'sessions')
assert(!existsSync(join(config, '..', 'sessions')), '配置目录不应写入对话')
assert(readdirSync(join(data, 'workspaces')).length > 0, '缺少独立工作区')
const temp = join(data, 'temp', 'pi-bash-test.log')
writeFileSync(temp, 'offline')
const history = readdirSync(sessions)
  .filter((name) => /^pi-.*\.jsonl$/.test(name))
  .map((name) => join(sessions, name))
  .find((path) => readFileSync(path, 'utf8').includes('PiLite QA response'))
assert(history, 'Missing recorded assistant response')
const before = readFileSync(history)
// Same-version maintenance exercises installer restart and preservation, not update discovery.
await delay(1500)
execFileSync(join(nsis, installer), ['/S', '/UPDATE', '/R', '/D=' + installDir], {
  env: {
    ...process.env,
    PI_OFFLINE: '1',
    PI_CODING_AGENT_DIR: join(dir, 'agent'),
  },
  timeout: 180000,
  windowsVerbatimArguments: true,
  stdio: 'ignore',
})
execFileSync(
  'powershell.exe',
  ['-NoProfile', '-NonInteractive', '-File', join(import.meta.dirname, 'restart-check.ps1'), exe, evidence],
  {
    timeout: 65000,
    stdio: 'inherit',
  },
)
assert(readFileSync(config).equals(saved), 'Maintenance changed encrypted settings')
assert(readFileSync(history).equals(before), 'Maintenance changed chat history')
console.log('Same-version reinstall with /UPDATE /R preserved encrypted settings and history')
await delay(1500)
function uninstall(keep) {
  execFileSync('pwsh.exe', [
    '-NoProfile', '-NonInteractive', '-File', join(import.meta.dirname, 'uninstall-check.ps1'),
    '-InstallDir', installDir, ...(keep ? ['-KeepData'] : []),
  ], { timeout: 160000, stdio: 'inherit' })
}
uninstall(true)
assert(
  !existsSync(exe) && !existsSync(join(installDir, 'runtime', 'session.mjs')),
  'Installed binaries were not removed',
)
assert(readFileSync(config).equals(saved), 'Uninstall changed encrypted settings')
assert(readFileSync(history).equals(before), 'Uninstall changed chat history')
assert.equal(readFileSync(temp, 'utf8'), 'offline')
console.log('取消勾选后仅移除程序，保留配置、对话和临时文件')
execFileSync(join(nsis, installer), ['/S', '/D=' + installDir], {
  timeout: 120000, windowsVerbatimArguments: true,
})
assert(readFileSync(history).equals(before) && readFileSync(config).equals(saved))
// 模拟另一个已登记的存储位置，验证卸载时不会删除同级项目和非会话文件。
const custom = join(dir, '项目', 'PiLite-Data')
const id = crypto.randomUUID()
const index = join(legacy, 'chat-roots.json')
const roots = JSON.parse(readFileSync(index, 'utf8'))
mkdirSync(join(custom, 'sessions'), { recursive: true })
mkdirSync(join(custom, 'workspaces', id), { recursive: true })
mkdirSync(join(custom, 'temp'))
writeFileSync(join(custom, '.pilite-id'), id)
writeFileSync(index, JSON.stringify({ ...roots, [custom]: id }))
const records = ['sessions/pi-' + id + '.jsonl', 'workspaces/' + id + '/file', 'temp/pi-bash-a123.log']
const other = ['../project.txt', 'sessions/other.jsonl', 'temp/other.log']
for (const file of [...records, ...other]) writeFileSync(join(custom, file), 'fixture')
const run = 'temp/pilite-' + id
mkdirSync(join(custom, run))
writeFileSync(join(custom, run, `.${id}.lock`), '')
writeFileSync(join(custom, run, 'cache.bin'), 'cache')
records.push(run)
uninstall(false)
for (const file of records) assert(!existsSync(join(custom, file)), file)
for (const file of other) assert.equal(readFileSync(join(custom, file), 'utf8'), 'fixture')
assert(!existsSync(data) && !existsSync(legacy) && !existsSync(config), '清理后仍有默认数据或配置')
assert(!existsSync(join(process.env.LOCALAPPDATA, 'com.songccrock.pilite.desktop')), '缓存未清理')
console.log('默认卸载已移除程序、对话目录、配置与缓存')
