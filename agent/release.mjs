import { createWriteStream } from 'node:fs'
import { readFile, rm, stat, writeFile } from 'node:fs/promises'
import { join } from 'node:path'
import { pipeline } from 'node:stream/promises'

const releases = 'https://github.com/song-cc-rock/PiLite/releases'
const versionPattern = /^(0|[1-9]\d{0,8})\.(0|[1-9]\d{0,8})\.(0|[1-9]\d{0,8})$/
function parse(version) {
  if (!versionPattern.test(version)) throw Error('Invalid stable version')
  return version.split('.').map(Number)
}

// The stable-release redirect doesn't consume the anonymous GitHub API quota.
export async function checkRelease(current, request = fetch) {
  const local = parse(current)
  const response = await request(`${releases}/latest`, {
    method: 'HEAD', redirect: 'manual', headers: { 'Cache-Control': 'no-cache' },
    signal: AbortSignal.timeout(15000),
  })
  const location = response.headers.get('location')
  if (![301, 302, 303, 307, 308].includes(response.status) || !location)
    throw Error(`HTTP ${response.status}`)
  const url = new URL(location, releases)
  const prefix = `${releases}/tag/v`
  if (!url.href.startsWith(prefix)) throw Error('Invalid stable version')
  const version = url.href.slice(prefix.length)
  const latest = parse(version)
  for (let i = 0; i < local.length; ++i) {
    if (latest[i] !== local[i]) return latest[i] > local[i] ? version : null
  }
  return null
}

export function assetName(platform, arch) {
  if (['x64', 'arm64'].includes(arch)) {
    if (platform === 'win32') return `PiLite-win-${arch}-setup.exe`
    if (platform === 'darwin') return `PiLite-macos-${arch}-test.dmg`
  }
  throw Error('Unsupported platform')
}

// The native host owns the private staging directory, verification and installation.
export async function downloadRelease(version, dir, send, request = fetch, platform = process) {
  parse(version)
  const asset = assetName(platform.platform, platform.arch)
  const base = `${releases}/download/v${version}/`
  const manifest = await request(base + 'SHA256SUMS.txt', { signal: AbortSignal.timeout(20000) })
  if (!manifest.ok) throw Error(`HTTP ${manifest.status}`)
  if (Number(manifest.headers.get('content-length')) > 16384) throw Error('manifest')
  const matches = (await manifest.text()).split(/\r?\n/).filter(line => line.slice(64) === `  ${asset}`)
  const digest = matches[0]?.slice(0, 64)
  if (matches.length !== 1 || !/^[0-9a-f]{64}$/.test(digest)) throw Error('manifest')
  const partial = join(dir, 'download.part'), meta = join(dir, 'identity')
  const identity = `${version}:${asset}:${digest}`
  if (await readFile(meta, 'utf8').catch(() => '') !== identity) {
    await rm(partial, { force: true })
    await writeFile(meta, identity)
  }
  let offset = (await stat(partial).catch(() => null))?.size || 0
  send({ progress: offset ? undefined : 0, downloading: true })
  const signal = AbortSignal.timeout(600000)
  let response = await request(base + asset, { signal, headers: offset ? { Range: `bytes=${offset}-` } : {} })
  if (response.status === 416 && offset) {
    await response.body?.cancel()
    response = await request(base + asset, { signal })
    offset = 0
  }
  if (response.status === 200) offset = 0
  else if (response.status !== 206 || !offset || !response.headers.get('content-range')?.startsWith(`bytes ${offset}-`))
    throw Error(`HTTP ${response.status}`)
  const length = Number(response.headers.get('content-length'))
  let bytes = offset, last = -1
  await pipeline(response.body, async function* (chunks) {
    for await (const chunk of chunks) {
      bytes += chunk.length
      if (bytes > 1024 ** 3) throw Error('oversize')
      const progress = length > 0 ? Math.min(100, Math.floor(100 * bytes / (offset + length))) : null
      if (progress !== last) send({ progress: last = progress })
      yield chunk
    }
  }, createWriteStream(partial, { flags: offset ? 'a' : 'w' }))
  if (!bytes) throw Error('empty')
  send({ digest })
}

if (import.meta.main) {
  const send = data => console.log(JSON.stringify(data))
  try {
    const [, , current, dir] = process.argv
    const version = await checkRelease(current)
    send({ version })
    if (dir && version) await downloadRelease(version, dir, send)
  } catch (error) {
    send({ error: error.message })
    process.exitCode = 1
  }
}
