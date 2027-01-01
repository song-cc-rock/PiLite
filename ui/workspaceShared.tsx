import { useEffect, useRef, type MouseEvent } from 'react'
import { invoke } from '@tauri-apps/api/core'
import { Icon } from './Icon'
import { shortcutLabel } from './i18n'

export const request = <T,>(root: string, request: { op: string; [key: string]: unknown }) =>
  invoke<T>('workspace', { root, request })
export const base = (path: string) => path.slice(path.lastIndexOf('/') + 1)
export const parent = (path: string) => path.slice(0, Math.max(0, path.lastIndexOf('/')))
export const join = (dir: string, name: string) => (dir ? `${dir}/${name}` : name)
export function absolute(root: string, path: string) {
  const sep = root.includes('\\') ? '\\' : '/'
  return root.replace(/[\\/]+$/, '') + sep + path.replaceAll('/', sep)
}
export function relative(root: string, path: string) {
  const dir = root.replaceAll('\\', '/').replace(/\/+$/, '') + '/'
  const file = path.replaceAll('\\', '/')
  return file.startsWith(dir) || (root.includes('\\') && file.toLowerCase().startsWith(dir.toLowerCase()))
    ? file.slice(dir.length)
    : file
}
const icons = new Map(
  Object.entries({
    ts: 'typescript',
    tsx: 'tsx',
    js: 'javascript',
    mjs: 'javascript',
    cjs: 'javascript',
    jsx: 'jsx',
    json: 'json',
    jsonl: 'json',
    css: 'css',
    less: 'css',
    scss: 'sass',
    html: 'html',
    htm: 'html',
    md: 'markdown',
    mdx: 'markdown',
    markdown: 'markdown',
    yml: 'yaml',
    yaml: 'yaml',
    toml: 'toml',
    lock: 'lock',
    ps1: 'powershell',
    psm1: 'powershell',
    psd1: 'powershell',
    cs: 'csharp',
    csx: 'csharp',
    xaml: 'markup',
    axaml: 'markup',
    csproj: 'project',
    sln: 'project',
    sh: 'bash',
    bash: 'bash',
    py: 'python',
    rs: 'rust',
    go: 'go',
    sql: 'database',
    graphql: 'graphql',
    gql: 'graphql',
    tf: 'terraform',
    hcl: 'terraform',
    docx: 'word',
    pdf: 'pdf',
    nsi: 'package',
    nsh: 'package',
    gitignore: 'git',
    gitattributes: 'git',
    gitmodules: 'git',
  }),
)
export function kind(path: string) {
  const name = base(path).toLowerCase()
  if (/^\.env(\.|$)/.test(name)) return 'env'
  if (/^license(\.|$)/.test(name)) return 'license'
  if (/^dockerfile(\.|$)/.test(name)) return 'docker'
  if (name === 'package-lock.json') return 'npmLock'
  if (name === 'pnpm-lock.yaml') return 'lock'
  if (/\.config\.[cm]?[tj]s$/.test(name)) return 'config'
  return icons.get(name.slice(name.lastIndexOf('.') + 1)) ?? 'file'
}
export function Tool({
  name,
  label,
  click,
  active,
  disabled,
  size = 14,
}: {
  name: string
  label: string
  click: (e: MouseEvent<HTMLButtonElement>) => void
  active?: boolean
  disabled?: boolean
  size?: number
}) {
  return (
    <button
      type="button"
      aria-label={shortcutLabel(label)}
      disabled={disabled}
      aria-pressed={active}
      className="ws-tool"
      onClick={click}
    >
      <Icon name={name} size={size} />
    </button>
  )
}
export type Notice = {
  action:
    | 'branches'
    | 'changes'
    | 'search'
    | 'collapse'
    | 'refresh'
    | 'more'
    | 'mention'
    | 'removed'
    | 'open'
    | 'state'
  path?: string
  x?: number
  y?: number
  diff?: boolean
  changes?: boolean
  search?: boolean
  count?: number
}
// Welcome shortcut: mount Workspace for this root first, then call
// notify(root, {action:'branches', x:buttonRect.left, y:buttonRect.bottom}).
// This only opens the menu; it never executes a Git action.
export function notify(root: string, detail: Notice) {
  window.dispatchEvent(new CustomEvent('pilite:workspace', { detail: { ...detail, root } }))
}
export function useNotices(root: string, handler: (notice: Notice) => void) {
  const callback = useRef(handler)
  useEffect(() => {
    callback.current = handler
  })
  useEffect(() => {
    function onEvent(event: Event) {
      const notice = (event as CustomEvent<Notice & { root: string }>).detail
      if (root === notice.root) callback.current(notice)
    }
    window.addEventListener('pilite:workspace', onEvent)
    return () => window.removeEventListener('pilite:workspace', onEvent)
  }, [root])
}
