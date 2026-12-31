// 仅由卸载程序在用户选择清理时调用。登记与目录标记必须匹配，绝不递归删除自选根目录。
const { existsSync, lstatSync, readFileSync, readdirSync, realpathSync, rmSync, rmdirSync } = require('node:fs')
const { basename, join, resolve } = require('node:path')
const index = join(process.argv[2], 'chat-roots.json')
const uuid = '[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}'
const workspace = new RegExp('^' + uuid + '$')
const history = new RegExp('^pi-' + uuid + '\\.jsonl$')

function localFolder(path) {
  const stat = lstatSync(path, { throwIfNoEntry: false })
  return stat?.isDirectory() && !stat.isSymbolicLink() && realpathSync.native(path) === path
}
function removeEmpty(path) {
  if (!readdirSync(path).length) rmdirSync(path)
}

if (existsSync(index)) {
  for (const [root, id] of Object.entries(JSON.parse(readFileSync(index, 'utf8')))) {
    if (!workspace.test(id) || !/^[a-z]:\\/i.test(root) || resolve(root) !== root) continue
    if (!['data', 'PiLite-Data'].includes(basename(root)) || !localFolder(root)) continue
    const marker = join(root, '.pilite-id')
    if (!lstatSync(marker, { throwIfNoEntry: false })?.isFile() || readFileSync(marker, 'utf8') !== id) continue
    if (root === resolve(process.execPath, '..', '..', 'data')) {
      rmSync(root, { recursive: true })
      continue
    }
    for (const [name, match] of [['sessions', history], ['workspaces', workspace], ['temp', /^pi-[\w-]+\.[\w]+$/]]) {
      const dir = join(root, name)
      if (!localFolder(dir)) continue
      for (const file of readdirSync(dir)) {
        const target = join(dir, file)
        if (name === 'temp' && file.startsWith('pilite-')) {
          const run = file.slice(7)
          if (!workspace.test(run) || !localFolder(target)) continue
          const lock = lstatSync(join(target, `.${run}.lock`), { throwIfNoEntry: false })
          if (lock?.isFile() && lock.size === 0) rmSync(target, { recursive: true })
          continue
        }
        if (!match.test(file)) continue
        if (name === 'workspaces' ? localFolder(target) : lstatSync(target).isFile())
          rmSync(target, { recursive: name === 'workspaces' })
      }
      removeEmpty(dir)
    }
    rmSync(marker)
    removeEmpty(root)
  }
}
