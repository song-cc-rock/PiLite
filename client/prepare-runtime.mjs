import {
  cpSync,
  existsSync,
  mkdirSync,
  readFileSync,
  readdirSync,
  realpathSync,
  rmSync,
} from 'node:fs'
import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import { basename, dirname, join } from 'node:path'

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
// 仅移除运行时依赖的类型声明、源码映射和编译缓存，保留插件可加载的 TypeScript 源码。
for (const file of readdirSync(join(dest, 'node_modules'), { recursive: true, withFileTypes: true })) {
  if (file.isFile() && /\.(?:d\.[cm]?ts|[cm]?[jt]s\.map|tsbuildinfo)$/.test(file.name))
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
    filter: (path) => !['.bin', '.npmrc', 'npmrc'].includes(basename(path)),
  })
}
