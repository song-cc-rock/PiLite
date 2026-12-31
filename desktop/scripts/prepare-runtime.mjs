import {
  cpSync,
  existsSync,
  mkdirSync,
  readFileSync,
  readdirSync,
  realpathSync,
  rmSync,
  writeFileSync,
} from 'node:fs'
import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import { basename, dirname, join } from 'node:path'

// Always package the target runner's Node and native modules, never the developer's node_modules.
const source = fileURLToPath(new URL('../../runtime/', import.meta.url))
const dest = fileURLToPath(new URL('../src-tauri/runtime/', import.meta.url))
const assets = fileURLToPath(new URL('../../assets/', import.meta.url))
const node = process.execPath,
  npm = process.env.npm_execpath
if (!npm || !process.version.startsWith('v24.')) throw Error('Use npm run resources with Node 24')
const dir = dirname(node)
const license = [
  join(dir, 'LICENSE'),
  join(dir, '..', 'LICENSE'),
  join(dir, '..', 'share', 'doc', 'node', 'LICENSE'),
].find((f) => existsSync(f))
if (!license) throw Error('Node.js LICENSE not found')
rmSync(dest, { recursive: true, force: true })
mkdirSync(dest)
for (const name of ['package.json', 'package-lock.json']) {
  const obj = JSON.parse(readFileSync(join(source, name), 'utf8'))
  // The original WPF packaging helper is an explicitly Windows-only dev dependency.
  delete (obj.packages?.[''] ?? obj).devDependencies
  if (obj.packages) delete obj.packages['node_modules/@esbuild/win32-x64']
  writeFileSync(join(dest, name), JSON.stringify(obj, null, 2))
}
execFileSync(
  node,
  [
    npm,
    'ci',
    '--omit=dev',
    '--ignore-scripts',
    '--no-audit',
    '--no-fund',
    '--no-bin-links',
    '--prefer-offline',
  ],
  { cwd: dest, stdio: 'inherit' },
)
for (const name of readdirSync(source).filter((n) => n.endsWith('.mjs')))
  cpSync(join(source, name), join(dest, name))
for (const name of ['OFL.txt', 'Pi-LICENSE.txt']) cpSync(join(assets, name), join(dest, name))
cpSync(license, join(dest, 'Node-LICENSE.txt'))
cpSync(node, join(dest, process.platform === 'win32' ? 'node.exe' : 'node'))

// Plugin installation must not depend on a global npm or a writable application directory.
// Package only the CLI and dependencies from the same Node distribution; never copy npmrc.
const cliRoot = dirname(dirname(realpathSync(npm)))
const cliPackage = JSON.parse(readFileSync(join(cliRoot, 'package.json'), 'utf8'))
if (cliPackage.name !== 'npm') throw Error('Expected npm CLI from Node 24')
const bundled = join(dest, 'npm-cli')
for (const name of ['LICENSE', 'package.json', 'bin/npm-cli.js', 'lib', 'node_modules']) {
  cpSync(join(cliRoot, name), join(bundled, name), {
    recursive: true,
    filter: (path) => !['.bin', '.npmrc', 'npmrc'].includes(basename(path)),
  })
}
