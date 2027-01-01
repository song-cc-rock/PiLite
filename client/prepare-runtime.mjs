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
import { basename, dirname, join, sep } from 'node:path'

// Always package the target runner's Node and native modules, never the developer's node_modules.
const source = fileURLToPath(new URL('../agent/', import.meta.url))
const dest = fileURLToPath(new URL('../dist/runtime/', import.meta.url))
const assets = fileURLToPath(new URL('../assets/', import.meta.url))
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
mkdirSync(dest, { recursive: true })
for (const name of ['package.json', 'package-lock.json']) cpSync(join(source, name), join(dest, name))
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
const modules = join(dest, 'node_modules')
// PiLite uses the unbundled SDK. Pi ships the same CLI and RPC entries twice;
// point its public entry points at the standalone files before dropping the copy.
// If upstream changes the layout, keep the bundle rather than break a plugin.
const pi = join(modules, '@earendil-works/pi-coding-agent')
const manifest = join(pi, 'package.json')
const pkg = JSON.parse(readFileSync(manifest, 'utf8'))
if (pkg.bin?.pi === 'dist/bundle/cli.js' && pkg.exports?.['./rpc-entry']?.import === './dist/bundle/rpc-entry.js' &&
    existsSync(join(pi, 'dist/cli.js')) && existsSync(join(pi, 'dist/rpc-entry.js'))) {
  pkg.bin.pi = 'dist/cli.js'
  pkg.exports['./rpc-entry'].import = './dist/rpc-entry.js'
  writeFileSync(manifest, JSON.stringify(pkg, null, 2) + '\n')
  rmSync(join(pi, 'dist/bundle'), { recursive: true, force: true })
}
// Only these SDKs' private TS mirrors are redundant. Keep both JS module
// formats, all licenses, Pi docs/examples, and loadable plugin TypeScript.
for (const sdk of ['openai', '@anthropic-ai/sdk']) {
  const dir = join(modules, sdk)
  if (existsSync(join(dir, 'index.mjs')) && existsSync(join(dir, 'index.js')))
    rmSync(join(dir, 'src'), { recursive: true, force: true })
}
const devFile = name => /\.(?:d\.[cm]?ts|[cm]?[jt]s\.map|tsbuildinfo)$/.test(name)
const native = join(modules, '@earendil-works/pi-tui/native')
for (const file of readdirSync(modules, { recursive: true, withFileTypes: true })) {
  if (!file.isFile()) continue
  const otherTarget = file.name.endsWith('.node') && file.parentPath.startsWith(native + sep) &&
    basename(file.parentPath) !== `${process.platform}-${process.arch}`
  if (devFile(file.name) || otherTarget || (file.name === 'CHANGELOG.md' && file.parentPath !== pi))
    rmSync(join(file.parentPath, file.name))
}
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
    filter: (path) => !['.bin', '.npmrc', 'npmrc', 'CHANGELOG.md'].includes(basename(path)) && !devFile(path),
  })
}
