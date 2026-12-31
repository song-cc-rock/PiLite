import { afterEach, expect, test } from 'vitest'
import { mkdtemp, readFile, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { assetName, checkRelease, downloadRelease } from '../agent/release.mjs'

const win = { platform: 'win32', arch: 'x64' }
const file = 'PiLite-win-x64-setup.exe'
let dir
afterEach(async () => { if (dir) await rm(dir, { force: true, recursive: true }) })

test('stable redirect uses numeric ordering and excludes unrelated or prerelease tags', async () => {
  const latest = tag => async (_, options) => {
    expect(options.redirect).toBe('manual')
    return new Response(null, { status: 302, headers: { location: `/song-cc-rock/PiLite/releases/tag/${tag}` } })
  }
  expect(await checkRelease('0.3.2', latest('v0.3.4'))).toBe('0.3.4')
  expect(await checkRelease('0.3.9', latest('v0.3.10'))).toBe('0.3.10')
  expect(await checkRelease('0.3.4', latest('v0.3.4'))).toBeNull()
  expect(await checkRelease('1.0.0', latest('v0.4.9'))).toBeNull()
  await expect(checkRelease('0.3.2', latest('v0.3.5-rc1'))).rejects.toThrow()
  await expect(checkRelease('0.3.2', async () => Response.redirect('https://example.org/v9.0.0'))).rejects.toThrow()
  expect(assetName('win32', 'arm64')).toBe('PiLite-win-arm64-setup.exe')
  expect(assetName('darwin', 'arm64')).toBe('PiLite-macos-arm64-unsigned.dmg')
  expect(assetName('darwin', 'x64')).toBe('PiLite-macos-x64-unsigned.dmg')
})

test('when HEAD is blocked, use the stable checksum redirect without calling the GitHub API', async () => {
  const releases = 'https://github.com/song-cc-rock/PiLite/releases'
  const fallback = (location, status = 403) => async (url, options) => {
    expect(options.redirect).toBe('manual')
    expect(options.headers['Cache-Control']).toBe('no-cache')
    if (options.method === 'HEAD') {
      expect(url).toBe(`${releases}/latest`)
      if (!status) throw new TypeError('fetch failed')
      return new Response(null, { status })
    }
    expect(options.method).toBe('GET')
    expect(url).toBe(`${releases}/latest/download/SHA256SUMS.txt`)
    return new Response(null, { status: 302, headers: { location } })
  }
  const latest = `${releases}/download/v0.3.10/SHA256SUMS.txt`
  expect(await checkRelease('0.3.9', fallback(latest))).toBe('0.3.10')
  expect(await checkRelease('0.3.10', fallback(latest, 405))).toBeNull()
  expect(await checkRelease('0.3.5', fallback(new URL(latest).pathname, 0))).toBe('0.3.10')
  for (const invalid of [latest.replace('github.com', 'example.org'), latest.replace('0.3.10', '0.3.10-rc1'),
    latest.replace('SHA256SUMS.txt', 'other.txt'), latest + '?v=2']) {
    await expect(checkRelease('0.3.5', fallback(invalid))).rejects.toThrow('Invalid stable version')
  }
})

test('resume only appends a matching release and digest; handle ignored Range without duplication', async () => {
  dir = await mkdtemp(join(tmpdir(), 'pilite-test-'))
  const partial = join(dir, 'download.part')
  const ranges = []
  const run = async (version, hash, body, range) => {
    const events = []
    await downloadRelease(version, dir, e => events.push(e), async (url, opts) => {
      expect(url).toContain(`/download/v${version}/`)
      if (url.endsWith('SHA256SUMS.txt')) return new Response(`${'b'.repeat(64)}  PiLite-win-arm64-setup.exe\n${hash.repeat(64)}  ${file}\r\n`)
      expect(url.endsWith('/' + file)).toBe(true)
      ranges.push(opts.headers.Range)
      return new Response(body, { status: range ? 206 : 200, headers: { 'content-range': range || '', 'content-length': String(body.length) } })
    }, win)
    expect(events.at(-1)).toEqual({ digest: hash.repeat(64) })
  }
  await run('0.3.4', 'a', 'abc')
  await run('0.3.4', 'a', 'de', 'bytes 3-4/5')
  expect(await readFile(partial, 'utf8')).toBe('abcde')
  await run('0.3.4', 'a', 'fresh')
  expect(await readFile(partial, 'utf8')).toBe('fresh')
  await run('0.3.4', 'b', 'changed')
  await run('0.3.5', 'b', 'new')
  expect(ranges).toEqual([undefined, 'bytes=3-', 'bytes=5-', undefined, undefined])
  expect(await readFile(partial, 'utf8')).toBe('new')
  await expect(run('0.3.5', 'b', 'oops', 'bytes 0-3/4')).rejects.toThrow()
  expect(await readFile(partial, 'utf8')).toBe('new')
})

test('invalid checksum manifest never starts a download', async () => {
  let calls = 0
  await expect(downloadRelease('0.3.4', '', () => {}, async () => {
    calls++
    return new Response(`bad  ${file}`)
  }, win)).rejects.toThrow('manifest')
  expect(calls).toBe(1)
})
