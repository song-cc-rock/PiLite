import { absolute, parent } from './workspaceShared'

export type Position = { line: number; column: number }
type Target = { url: string } | ({ path: string } & Position)
const drive = /^[a-z]:\//i
const device = /^(?:con|conin\$|conout\$|prn|aux|nul|com[0-9¹²³]|lpt[0-9¹²³]) *(?:\.|$)/i
const control = /[\x00-\x1f\x7f-\x9f]/

// Parse once, without probing the filesystem. Never hand a local URI to an opener.
export function parseLink(raw: string, inline = false): Target | undefined {
  if (!raw || raw.length > 8192 || control.test(raw)) return
  try {
    if (/^https?:\/\//i.test(raw)) {
      if (/\\/.test(raw) || !/^https?:\/\/[^/?#]+/i.test(raw) || /^https?:\/\/[^/?#]*@/i.test(raw)) return
      const url = new URL(raw)
      if (url.hostname && !url.username && !url.password) return { url: url.href }
      return
    }
    // Do not reinterpret a drive-relative path or a scheme with a numeric
    // payload as a bare filename with a line suffix.
    if (/^(?:[a-z]|javascript|data|vbscript|https?|ftp|file|mailto):\d/i.test(raw)) return
    const suffix = /(?:#L(\d+)(?:C(\d+)|-L?\d+)?|:(\d+)(?::(\d+))?)$/i.exec(raw)
    const line = Number(suffix?.[1] ?? suffix?.[3] ?? 0)
    const column = Number(suffix?.[2] ?? suffix?.[4] ?? 0)
    if (!Number.isSafeInteger(line) || !Number.isSafeInteger(column)) return
    const address = suffix ? raw.slice(0, suffix.index) : raw.split('#')[0]
    const fileUri = /^file:\/\/\//i.test(address)
    const decoded = decodeURIComponent(fileUri ? address.slice(8) : address).replaceAll('\\', '/')
    if (fileUri && !drive.test(decoded)) return
    const path = decoded.replace(/^\/(?=[a-z]:\/)/i, '')
    if (!path || path.startsWith('/') || control.test(path)) return
    const rest = path.replace(drive, '')
    if (/[<>:"|?*]/.test(rest) || rest.startsWith('/')) return
    for (const part of rest.split('/')) {
      if (part === '.' || part === '..') continue
      if (device.test(part) || /[ .]$/.test(part) || /^\.git$/i.test(part)) return
    }
    if (inline) {
      if ((raw.includes(' ') && !drive.test(path)) || !/\.[a-z0-9]{1,12}$/i.test(path)) return
      if (!line && !path.includes('/') && !/\.(md|cs|csproj|js|ts|json|py|xaml|txt|html|css|yml)$/i.test(path))
        return
    }
    return { path, line, column }
  } catch {
    return
  }
}

// The document path, when present, is project-relative. Resolve dot segments
// before the boundary check; never substitute an untrusted path for the IPC root.
export function resolveLink(root: string, document: string, path: string) {
  const project = root.replaceAll('\\', '/').replace(/\/+$/, '')
  if (!root || project.startsWith('//')) return
  const full = drive.test(path) ? path : `${project}/${parent(document)}/${path}`
  const parts: string[] = []
  for (const part of full.replace(drive, '').split('/')) {
    if (part === '..') parts.pop()
    else if (part && part !== '.') parts.push(part)
  }
  const file = (drive.test(full) ? full.slice(0, 2) : '') + '/' + parts.join('/')
  const fold = (s: string) => (drive.test(full) ? s.toLowerCase() : s)
  if (!fold(file + '/').startsWith(fold(project + '/'))) return { full: file, relative: undefined }
  const relative = file.slice(project.length + 1)
  return { full: relative ? absolute(root, relative) : root, relative }
}
