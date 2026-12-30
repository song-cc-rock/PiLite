// Test the exact packaged script tree, not the Node install on the build host.
import { execFileSync } from 'node:child_process'
import { mkdtempSync, copyFileSync, rmSync } from 'node:fs'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
const root = fileURLToPath(new URL('../src-tauri/', import.meta.url))
const folder = mkdtempSync(join(root, 'runtime-test-'))
try {
  const test = join(folder, 'pi.mjs')
  copyFileSync(new URL('../../tests/pi.mjs', import.meta.url), test)
  execFileSync(join(root, 'runtime', process.platform === 'win32' ? 'node.exe' : 'node'), [test], {
    stdio: 'inherit',
    timeout: 120000,
  })
} finally {
  rmSync(folder, { recursive: true, force: true })
}
