import { invoke } from '@tauri-apps/api/core'

// FileSuggestions.cs skips generated directories even when they are explicitly typed.
const skip = new Set([
  '.git',
  '.hg',
  '.svn',
  '.vs',
  'node_modules',
  'bin',
  'obj',
  'target',
  'dist',
  'build',
  '__pycache__',
  '.venv',
])
interface Entry {
  path: string
  dir: boolean
}

export async function fileSuggestions(root: string, query: string, signal: AbortSignal) {
  const normalized = query.replaceAll('\\', '/').replace(/^\.\//, '')
  const bits = normalized.split('/')
  const term = bits.pop()!.toLowerCase()
  const invalid = (bit: string) => !bit || bit === '.' || bit === '..' || skip.has(bit.toLowerCase())
  if (normalized.includes(':') || bits.some(invalid) || term === '..') return []
  const path = bits.join('/')
  const list = (query: string) =>
    invoke<Entry[]>('workspace', { root, request: { op: 'list', path, query, hidden: false } })
  const rows = new Map<string, Entry & { name: string }>()
  function collect(entries: Entry[]) {
    for (const entry of entries) {
      const parts = entry.path.split('/')
      const name = parts.pop()!.toLowerCase()
      // Workspace search matches the full relative path. @ matches the basename only.
      if (!name.includes(term) || name === '.git' || (entry.dir && skip.has(name)) || parts.some(invalid))
        continue
      rows.set(entry.path, { ...entry, name })
    }
  }
  collect(await list(''))
  if (term && rows.size < 20 && !signal.aborted) collect(await list(term))
  return [...rows.values()]
    .sort(
      (a, b) =>
        Number(b.name.startsWith(term)) - Number(a.name.startsWith(term)) ||
        Number(b.dir) - Number(a.dir) ||
        (a.name < b.name ? -1 : a.name > b.name ? 1 : 0),
    )
    .slice(0, 20)
    .map((f) => f.path + (f.dir ? '/' : ''))
}

// A textarea has no line index API. Compare the rendered height up to the caret
// to the first/full line range only when attempting history navigation.
export function atHistoryEdge(el: HTMLTextAreaElement, up: boolean) {
  const pos = el.selectionStart
  if (pos !== el.selectionEnd) return false
  const before = el.value.slice(0, pos)
  if ((up ? before : el.value.slice(pos)).includes('\n')) return false
  if (!el.clientWidth || (up ? pos === 0 : pos === el.value.length)) return true
  const mirror = document.createElement('div')
  const style = getComputedStyle(el)
  for (const key of [
    'font',
    'line-height',
    'letter-spacing',
    'word-spacing',
    'white-space',
    'overflow-wrap',
    'word-break',
    'tab-size',
  ])
    mirror.style.setProperty(key, style.getPropertyValue(key))
  Object.assign(mirror.style, {
    position: 'fixed',
    visibility: 'hidden',
    width: `${el.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight)}px`,
  })
  document.body.append(mirror)
  const height = (value: string) => {
    mirror.textContent = value + '\u200b'
    return mirror.offsetHeight
  }
  const edge = height(before) === height(up ? '' : el.value)
  mirror.remove()
  return edge
}
