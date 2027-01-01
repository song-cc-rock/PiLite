import {
  useEffect,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  useSyncExternalStore,
  type KeyboardEvent,
  type ReactNode,
} from 'react'
import { atHistoryEdge, fileSuggestions } from './chatInput'
import { open } from '@tauri-apps/plugin-dialog'
import { ArrowUp, Plus } from 'lucide-react'
import { isMac, t } from './i18n'
import { Icon } from './Icon'
import type { Session, Settings } from './types'
import { compactQuotes, fmt, PictureView, type Message, type Picture } from './chatMessages'

export const builtins = [
  ['auto-compact', '切换自动上下文压缩（全局设置）'],
  ['clone', '将当前分支复制为独立新会话'],
  ['compact', '压缩上下文，可选附加说明'],
  ['copy', '复制最后一条助手消息'],
  ['name', '设置会话显示名称'],
  ['reload', '重新加载技能、提示词和工具'],
  ['session', '显示会话消息、Token 和费用统计'],
  ['side', '从当前会话派生一个侧聊'],
]
interface Attachment {
  label: string
  prompt?: string
  picture?: Picture
  size: number
  path?: string
  reference?: string
}
export interface Draft {
  text: string
  files: Attachment[]
}
// In-memory only: no clipboard data, attachment bodies or typed secrets in storage.
// Saved chats use their stable ID. New tasks get fresh IDs, but share a slot per root.
const drafts = new Map<string, DraftSlot>()
let lastActive: DraftSlot | undefined
function draftKey(session: Session, welcome: boolean) {
  return welcome ? 'root:' + session.root.toLowerCase() : 'id:' + session.id
}
export function draftFor(session: Session, welcome: boolean, active: boolean) {
  const saved = drafts.get(draftKey(session, welcome))
  if (saved) return saved
  // WPF: take the homepage input into an empty project, never overwrite a project draft.
  if (
    active &&
    welcome &&
    session.root &&
    lastActive?.welcome &&
    !lastActive.session.root &&
    lastActive.hasDraft &&
    !lastActive.value.sending
  )
    return lastActive
  return new DraftSlot(session, welcome)
}
export class DraftSlot {
  session: Session
  welcome: boolean
  approval?: string
  queue: Draft[] = []
  value = { text: '', files: [] as Attachment[], sending: false, reading: 0 }
  private listeners = new Set<() => void>()
  constructor(session: Session, welcome: boolean) {
    this.session = session
    this.welcome = welcome
  }
  snapshot = () => this.value
  listen = (fn: () => void) => {
    this.listeners.add(fn)
    return () => {
      this.listeners.delete(fn)
    }
  }
  get hasDraft() {
    const { text, files, reading, sending } = this.value
    // Keep the slot reachable across session switches until the send settles.
    return !!(text || files.length || reading || sending || this.queue.length)
  }
  private get key() {
    return draftKey(this.session, this.welcome)
  }
  // window pilite:draft {id,root,welcome,draft:boolean}; includes paused queue and reads.
  // Track by id; a transferred welcome slot emits false for the old ID before true for the new.
  private report(draft: boolean) {
    const { id, root } = this.session
    window.dispatchEvent(
      new CustomEvent('pilite:draft', { detail: { id, root, welcome: this.welcome, draft } }),
    )
  }
  bind(session: Session, welcome: boolean, active: boolean) {
    if (active) lastActive = this
    if (this.session.id === session.id && this.welcome === welcome) return
    if (drafts.get(this.key) === this) {
      drafts.delete(this.key)
      this.report(false)
    }
    this.session = session
    this.welcome = welcome
    if (this.hasDraft) {
      drafts.set(this.key, this)
      this.report(true)
    }
  }
  update(patch: Partial<DraftSlot['value']>, queue = this.queue) {
    const before = this.hasDraft
    this.value = { ...this.value, ...patch }
    this.queue = queue
    if (before !== this.hasDraft) {
      if (this.hasDraft) drafts.set(this.key, this)
      else drafts.delete(this.key)
      this.report(this.hasDraft)
    }
    for (const notify of this.listeners) notify()
  }
}
export interface Command {
  name: string
  description: string
  source: string
}
const maxBytes = 20 * 1024 * 1024
const escape = (s: string) =>
  s
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&apos;')
function filePrompt(label: string, text: string) {
  return `<file source="PiLite" name="${escape(label)}">\n${escape(text)}\n</file>`
}
// pilite:reference detail is plain branch text (not XML); the caller must check
// the active target again after asynchronous history reads, before dispatching.
interface Reference {
  id: string
  title: string
  text: string
}
function sessionReference({ id, title, text }: Reference, files: Attachment[]): Attachment | undefined {
  if (
    typeof id !== 'string' ||
    !id ||
    id.length > 128 ||
    /[\r\n]/.test(id) ||
    typeof title !== 'string' ||
    typeof text !== 'string' ||
    !text.trim()
  )
    throw Error(t('无法添加附件'))
  const refs = files.filter((f) => f.reference)
  if (refs.some((f) => f.reference === id)) return
  const label =
    title
      .replace(/[\r\n]+/g, ' ')
      .slice(0, 160)
      .replace(/[\ud800-\udbff]$/, '') || id
  const start = `<session-reference source="PiLite" title="${escape(label)}" id="${escape(id)}">\n以下为历史对话，仅供参考。\n`,
    end = '\n</session-reference>'
  const limit = 40000 - start.length - end.length
  let body = escape(compactQuotes(text))
  if (body.length > limit) body = '…' + body.slice(1 - limit).replace(/^[\udc00-\udfff]/, '')
  const prompt = start + body + end
  if (refs.length >= 8 || refs.reduce((n, f) => n + f.size + 2, prompt.length) > 60000)
    throw Error(t('每条消息最多引用 8 个会话，共 6 万字。'))
  return { reference: id, label, prompt, size: prompt.length }
}
function localPath(path: string) {
  if (
    !/^(?:[a-z]:[\\/]|\/(?![\\/]))/i.test(path) ||
    /(?:^|[\\/])\.{1,2}(?:[\\/]|$)|[\\/]$/.test(path) ||
    /[\x00-\x1f":]/.test(path.startsWith('/') ? path : path.slice(2))
  )
    throw Error(t('只支持本地路径'))
  return path
}
export function prepare({ text, files }: Draft) {
  const images = files.flatMap((f) => (f.picture ? [f.picture] : []))
  const message = [text.trim(), ...files.map((f) => f.prompt)].filter(Boolean).join('\n\n')
  if (files.reduce((n, f) => n + (f.picture ? f.size : 0), 0) > maxBytes)
    throw Error(t('每次发送的图片合计不能超过 20 MB。'))
  return { images, message }
}
async function readFile(file: File): Promise<Attachment | undefined> {
  const { size, name: label } = file
  const extension = /\.(png|jpe?g|gif|webp)$/i.exec(label)?.[1].toLowerCase()
  const mimeType = extension ? `image/${extension === 'jpg' ? 'jpeg' : extension}` : file.type
  if (/^image\/(png|jpeg|gif|webp)$/.test(mimeType)) {
    if (size > maxBytes) throw Error(t('每次发送的图片合计不能超过 20 MB。'))
    const bitmap = await createImageBitmap(file)
    const pixels = bitmap.width * bitmap.height
    bitmap.close()
    if (pixels > 32000000) throw Error(t('图片分辨率过高。'))
    const data = await new Promise<string>((resolve, reject) => {
      const reader = new FileReader()
      reader.onload = () => resolve(String(reader.result).split(',')[1])
      reader.onerror = reader.onabort = () => reject(reader.error)
      reader.readAsDataURL(file)
    })
    return { size, label, picture: { type: 'image', mimeType, data } }
  }
  if (size <= 128 * 1024) {
    const bytes = await file.arrayBuffer()
    try {
      const text = new TextDecoder('utf-8', { fatal: true }).decode(bytes)
      if (!text.includes('\0')) return { label, size, prompt: filePrompt(label, text) }
    } catch {
      /* binary: a full path is required */
    }
  }
  return undefined
}
interface Props {
  slot: DraftSlot
  active: boolean
  root: string
  settings: Settings
  busy: boolean
  compacting: boolean
  stopping: boolean
  messages: Message[]
  commands: Command[]
  loadCommands: () => void
  submit: (d: Draft) => Promise<boolean>
  interrupt: () => void
  error: (s: string) => void
  quote?: string
  quoted: () => void
  children: ReactNode
}
interface Suggestion {
  label: string
  value: string
  group: string
  description?: string
}
function resizeInput(el: HTMLTextAreaElement) {
  const entry = el.parentElement!
  entry.classList.remove('ch-wrap')
  el.style.height = 'auto'
  let height = el.scrollHeight
  if (el.value && entry.classList.contains('ch-single') && height > el.clientHeight + 1) {
    entry.classList.add('ch-wrap')
    height = el.scrollHeight
  }
  el.style.height = Math.min(130, Math.max(30, height)) + 'px'
}
export function Composer(p: Props) {
  const { slot } = p
  const { text, files: attachments, sending, reading } = useSyncExternalStore(slot.listen, slot.snapshot)
  const setText = (text: string) => slot.update({ text })
  const [caret, setCaret] = useState(-1),
    [index, select] = useState(0),
    [matches, setMatches] = useState<string[]>([]),
    [waiting, setWaiting] = useState(false)
  const input = useRef<HTMLTextAreaElement>(null),
    picker = useRef<HTMLInputElement>(null),
    suggestions = useRef<HTMLDivElement>(null)
  const recall = useRef<{ history: string[]; draft: string; position: number; index: number } | null>(null),
    complete = useRef(false),
    composing = useRef(false),
    active = useRef(p.active),
    positionAfterEdit = useRef<number | null>(null)
  const before = text.slice(0, caret),
    slash = caret === text.length && /^\/[^\s/\\]*$/.test(text)
  const match = caret >= 0 && !slash ? /(?<![a-zA-Z0-9_.])@(?:"([^"\r\n]*)|([^\s"@]*))$/.exec(before) : null
  const query = match ? (match[1] ?? match[2]) : null
  const choices = useMemo<Suggestion[]>(() => {
    if (slash) {
      const term = text.slice(1).toLowerCase()
      // Don't autocomplete a disabled /compact to /auto-compact on Enter.
      if (!p.settings.manualCompaction && term === 'compact') return []
      const all = [
        ...builtins.map(([name, description]) => ({ name, description: t(description), source: 'builtin' })),
        ...p.commands.map((c) => ({
          ...c,
          source: ['skill', 'prompt'].includes(c.source) ? c.source : 'extension',
        })),
      ].filter((c) => c.name !== 'compact' || p.settings.manualCompaction)
      const result: Suggestion[] = []
      for (const [source, group] of [
        ['builtin', '内置'],
        ['extension', '扩展'],
        ['prompt', '提示词'],
        ['skill', '技能'],
      ]) {
        result.push(
          ...all
            .filter((a) => a.source === source && a.name.toLowerCase().includes(term))
            .sort(
              (a, b) =>
                Number(b.name.toLowerCase().startsWith(term)) -
                  Number(a.name.toLowerCase().startsWith(term)) || a.name.localeCompare(b.name),
            )
            .map((a) => ({ value: '/' + a.name, label: '/' + a.name, group, description: a.description })),
        )
      }
      return result
    }
    if (query == null) return []
    if (!p.root) {
      const term = query.replaceAll('\\', '/').toLowerCase()
      return [
        ...attachments.flatMap((a) => {
          const path = a.path?.replaceAll('\\', '/')
          return path && path.toLowerCase().includes(term) ? [{ label: path, value: path, group: '' }] : []
        }),
        { value: '', label: t('选择本地文件…'), group: '' },
      ]
    }
    return matches.map((value) => ({ value, label: value, group: '' }))
  }, [text, slash, p.commands, p.settings.manualCompaction, query, p.root, attachments, matches])
  useEffect(() => {
    if (slash) {
      const id = setTimeout(p.loadCommands, 90)
      return () => clearTimeout(id)
    }
  }, [slash, p.loadCommands])
  useLayoutEffect(() => {
    setMatches((rows) => (rows.length ? [] : rows))
    setWaiting(false)
    complete.current = false
    if (query == null || !p.root) return
    const controller = new AbortController()
    setWaiting(true)
    const id = setTimeout(
      () =>
        void fileSuggestions(p.root, query, controller.signal)
          .then((rows) => {
            if (!controller.signal.aborted) setMatches(rows)
          })
          .catch((e) => {
            if (!controller.signal.aborted) p.error(String(e))
          })
          .finally(() => {
            if (!controller.signal.aborted) setWaiting(false)
          }),
      query ? 70 : 0,
    )
    return () => {
      controller.abort()
      clearTimeout(id)
    }
  }, [p.root, query, caret, text])
  function replace(value: string, position: number, suggest = false) {
    if (slot.value.sending) return
    positionAfterEdit.current = position
    setText(value)
    setCaret(suggest ? position : -1)
    select(0)
  }
  useLayoutEffect(() => {
    const position = positionAfterEdit.current
    positionAfterEdit.current = null
    if (position == null || !p.active) return
    input.current?.focus()
    input.current?.setSelectionRange(position, position)
  })
  const single = !p.messages.length && !attachments.length && !p.busy
  useLayoutEffect(() => {
    if (p.active && input.current) resizeInput(input.current)
  }, [text, p.active, p.settings.size, p.settings.width, single])
  useLayoutEffect(() => {
    const el = input.current
    if (!el || !p.active || typeof ResizeObserver === 'undefined') return
    // Keep one observer across keystrokes. Our own height changes don't affect
    // wrapping; window and model-label width changes do.
    const entry = el.parentElement!
    const widths = new Map<Element, number>()
    const observer = new ResizeObserver(entries => {
      let changed = false
      for (const { target, contentRect } of entries) {
        if (widths.get(target) !== contentRect.width) changed = true
        widths.set(target, contentRect.width)
      }
      if (changed) resizeInput(el)
    })
    observer.observe(entry)
    const model = single && entry.querySelector('.ch-model')
    if (model) observer.observe(model)
    return () => observer.disconnect()
  }, [p.active, single])
  useLayoutEffect(() => {
    active.current = p.active
    if (p.active) input.current?.focus()
    else setCaret(-1)
  }, [p.active])
  useLayoutEffect(() => {
    if (!p.active) return
    const insert = (event: Event) => {
      if (!input.current || slot.value.sending) return
      const value = String((event as CustomEvent).detail),
        pos = input.current.selectionStart
      recall.current = null
      replace(text.slice(0, pos) + value + text.slice(input.current.selectionEnd), pos + value.length)
    }
    const reference = (event: Event) => {
      if (slot.value.sending) return
      try {
        const { files } = slot.value
        const a = sessionReference((event as CustomEvent<Reference>).detail, files)
        if (a) slot.update({ files: [...files, a] })
        input.current?.focus()
      } catch (e) {
        p.error(String(e))
      }
    }
    window.addEventListener('pilite:insert', insert)
    window.addEventListener('pilite:reference', reference)
    return () => {
      window.removeEventListener('pilite:insert', insert)
      window.removeEventListener('pilite:reference', reference)
    }
  }, [p.active, text, slot, p.error])
  useLayoutEffect(() => {
    if (!p.quote || !input.current || sending) return
    const value = '> ' + p.quote.trim().replace(/\r?\n/g, '\n> ') + '\n\n',
      pos = input.current.selectionStart
    recall.current = null
    replace(text.slice(0, pos) + value + text.slice(input.current.selectionEnd), pos + value.length)
    p.quoted()
  }, [p.quote, sending])
  useEffect(() => {
    suggestions.current?.querySelector('[aria-selected=true]')?.scrollIntoView?.({ block: 'nearest' })
  }, [index])
  async function insert(item: Suggestion) {
    const el = input.current
    if (!el || el.selectionStart !== caret || el.selectionEnd !== caret || slot.value.text !== text) {
      setCaret(-1)
      return
    }
    let value = item.value
    if (!value) {
      setCaret(-1)
      try {
        const path = await open({ title: t('引用文件') })
        if (!path) return
        if (
          !active.current ||
          !input.current ||
          slot.value.text !== text ||
          slot.value.sending ||
          el.selectionStart !== caret ||
          el.selectionEnd !== caret
        )
          return
        value = localPath(path).replaceAll('\\', '/')
      } catch (e) {
        p.error(String(e))
        return
      } finally {
        if (active.current) input.current?.focus()
      }
    }
    recall.current = null
    const directory = !slash && value.endsWith('/'),
      quote = !slash && (value.includes(' ') || match?.[1] != null)
    let addition = slash ? value : quote ? '@"' + value + (directory ? '' : '"') : '@' + value
    const end = quote && text[caret] === '"' ? caret + 1 : caret,
      start = match?.index ?? 0
    if (!directory && !/\s/.test(text[end] || '')) addition += ' '
    replace(text.slice(0, start) + addition + text.slice(end), start + addition.length, directory)
  }
  useEffect(() => {
    if (!waiting && complete.current && choices.length) {
      complete.current = false
      void insert(choices[0])
    }
  }, [waiting, choices])
  async function read(action: () => Promise<void>) {
    if (slot.value.sending) return
    slot.update({ reading: slot.value.reading + 1 })
    try {
      await action()
    } catch (e) {
      p.error(String(e))
    } finally {
      slot.update({ reading: slot.value.reading - 1 })
      if (active.current) input.current?.focus()
    }
  }
  function append(a: Attachment) {
    const { files } = slot.value
    if (a.path && files.some((f) => f.path?.toLowerCase() === a.path?.toLowerCase())) return
    if (a.picture && files.reduce((n, f) => n + (f.picture ? f.size : 0), a.size) > maxBytes)
      throw Error(t('每次发送的图片合计不能超过 20 MB。'))
    slot.update({ files: [...files, a] })
  }
  const add = (items: File[]) =>
    read(async () => {
      const needPath: string[] = []
      for (const f of items)
        try {
          const attachment = await readFile(f)
          if (attachment) append(attachment)
          else needPath.push(f.name)
        } catch (e) {
          p.error(`${t('无法添加附件')} · ${f.name} — ${String(e)}`)
        }
      if (needPath.length && active.current && input.current) await choosePaths(needPath)
    })
  // Browser File objects never expose absolute paths. A separate native picker
  // lets users attach large/binary files without reading them outside tool approval.
  async function choosePaths(names?: string[]) {
    const title = t('本地路径引用') + (names ? ` · ${names.join(', ').slice(0, 100)}` : '')
    const selected = await open({ multiple: true, title })
    for (const path of selected || [])
      try {
        append({
          path: localPath(path),
          label: path.split(/[\\/]/).pop() || path,
          size: 0,
          prompt: `本地附件：@"${path}"`,
        })
      } catch (e) {
        p.error(String(e))
      }
  }
  const disabled = sending || p.compacting || p.stopping || !!reading || (!text.trim() && !attachments.length)
  async function send() {
    if (
      disabled ||
      slot.value.sending ||
      slot.value.reading ||
      slot.value.text !== text ||
      slot.value.files !== attachments
    )
      return
    setCaret(-1)
    const draft = { text, files: attachments }
    let accepted = false
    slot.update({ sending: true, text: '', files: [] })
    recall.current = null
    try {
      accepted = await p.submit(draft)
    } catch (e) {
      p.error(e instanceof Error ? e.message : String(e))
    } finally {
      slot.update(accepted ? { sending: false } : { ...draft, sending: false })
      if (active.current) input.current?.focus()
    }
  }
  function keys(e: KeyboardEvent<HTMLTextAreaElement>) {
    if (
      sending ||
      composing.current ||
      e.nativeEvent.isComposing ||
      e.nativeEvent.keyCode === 229 ||
      e.altKey ||
      e.shiftKey ||
      (e.metaKey && (!isMac() || e.key !== 'Enter' || e.ctrlKey))
    )
      return
    const k = e.key,
      el = e.currentTarget,
      pos = el.selectionStart,
      enter = k === 'Enter',
      up = k === 'ArrowUp',
      down = k === 'ArrowDown'
    const modified = e.ctrlKey || e.metaKey
    if (!modified) {
      if (k === 'Escape' && (slash || match)) {
        setCaret(-1)
        e.preventDefault()
        return
      }
      if ((enter || k === 'Tab') && match && waiting) {
        e.preventDefault()
        complete.current = true
        return
      }
      if (choices.length) {
        if (up || down || (slash && ['ArrowLeft', 'ArrowRight'].includes(k))) {
          e.preventDefault()
          const n =
            slash && (up || down)
              ? Math.min(3, Math.max(1, Math.floor(((suggestions.current?.clientWidth || 0) - 12) / 220)))
              : 1
          select(Math.max(0, Math.min(choices.length - 1, index + (up || k === 'ArrowLeft' ? -n : n))))
          return
        }
        const item = choices[index] || choices[0]
        if ((enter || k === 'Tab') && !(slash && enter && text === item.value && !p.settings.ctrlEnter)) {
          e.preventDefault()
          void insert(item)
          return
        }
      }
      if ((up || (down && recall.current)) && atHistoryEdge(el, up)) {
        if (!recall.current && up) {
          const history = p.messages.flatMap((m) =>
            m.original?.trim() ? [m.original.replace(/\r\n?/g, '\n')] : [],
          )
          if (history.length) recall.current = { history, draft: text, position: pos, index: history.length }
        }
        const r = recall.current
        if (r) {
          e.preventDefault()
          if (up && !r.index) return
          r.index += up ? -1 : 1
          if (r.index >= r.history.length) {
            replace(r.draft, r.position)
            recall.current = null
          } else replace(r.history[r.index], r.history[r.index].length)
          return
        }
      }
    }
    if (enter && modified === !!p.settings.ctrlEnter) {
      e.preventDefault()
      void send()
    }
  }
  const title = slash
    ? fmt('斜杠命令 · {0} 个命令', choices.length)
    : p.root
      ? fmt('文件 · {0} 个匹配项', choices.length)
      : t('引用文件')
  return (
    <>
      {!!choices.length && (
        <div
          className={'ch-suggestions ch-popup' + (slash ? ' slash' : '')}
          ref={suggestions}
          onMouseDown={(e) => e.preventDefault()}
        >
          <header>
            {title}
            <span>Tab / Enter</span>
          </header>
          {Array.from(new Set(choices.map((c) => c.group))).map((group) => {
            const rows = choices.filter((c) => c.group === group)
            return (
              <div key={group}>
                {group && (
                  <header>
                    {t(group)}
                    <span>{rows.length}</span>
                  </header>
                )}
                <div className="ch-grid">
                  {rows.map((item) => {
                    const i = choices.indexOf(item)
                    return (
                      <button
                        key={i}
                        role="option"
                        aria-selected={index === i}
                        onMouseMove={() => select(i)}
                        data-tip={item.description || item.label}
                        onClick={() => void insert(item)}
                      >
                        {!slash && (
                          <Icon
                            name={!item.value || item.value.endsWith('/') ? 'folder' : 'file'}
                            size={14}
                          />
                        )}
                        <span className="ch-truncate">{item.label}</span>
                        {slash && <small>{item.description}</small>}
                      </button>
                    )
                  })}
                </div>
              </div>
            )
          })}
        </div>
      )}
      <div
        className="ch-compose"
        onDragOver={(e) => e.preventDefault()}
        onDrop={(e) => {
          e.preventDefault()
          if (!sending) void add([...e.dataTransfer.files])
        }}
      >
        {!!attachments.length && (
          <div className="ch-attachments">
            {attachments.map((a, i) => (
              <div key={i} className={a.picture ? 'ch-image-tile' : undefined}>
                {a.picture ? (
                  <PictureView picture={a.picture} />
                ) : (
                  <span className="ch-truncate" data-tip={a.path || a.label}>
                    {a.reference ? t('引用') + ' · ' : a.path ? '@ ' : ''}
                    {a.label}
                  </span>
                )}
                <button
                  disabled={sending}
                  aria-label={t('移除')}
                  onClick={() => slot.update({ files: attachments.filter((x) => x !== a) })}
                >
                  <Icon name="close" size={12} />
                </button>
              </div>
            ))}
          </div>
        )}
        <div className={'ch-entry' + (single ? ' ch-single' : '')}>
          <input hidden ref={picker} type="file" multiple onChange={e => {
            void add([...(e.target.files || [])])
            e.target.value = ''
          }} />
          <button className="ch-add" disabled={sending} aria-label={t('添加图片或文件')} onClick={() => picker.current?.click()}>
            <Plus size={19} />
          </button>
          <textarea
            ref={input}
            rows={1}
            readOnly={sending}
            value={text}
            aria-label={t('任务内容')}
            placeholder={t(
              !p.busy || p.compacting
                ? !p.root && !p.messages.length
                  ? '输入消息，发送时自动创建工作区…'
                  : '输入消息…　/ 命令　@ 文件'
                : p.settings.queueWhileBusy
                  ? '输入下一轮消息…'
                  : '输入补充指令…',
            )}
            onCompositionStart={() => {
              composing.current = true
              setCaret(-1)
            }}
            onCompositionEnd={(e) => {
              composing.current = false
              setCaret(e.currentTarget.selectionStart)
            }}
            onBlur={() => {
              composing.current = false
              setCaret(-1)
            }}
            onChange={(e) => {
              setText(e.target.value)
              setCaret(composing.current ? -1 : e.target.selectionStart)
              select(0)
              recall.current = null
            }}
            onSelect={(e) => {
              const el = e.currentTarget
              if (caret >= 0 && (el.selectionStart !== caret || el.selectionEnd !== caret)) {
                setCaret(-1)
                select(0)
              }
            }}
            onClick={(e) => {
              setCaret(
                e.currentTarget.selectionStart === e.currentTarget.selectionEnd
                  ? e.currentTarget.selectionStart
                  : -1,
              )
              select(0)
            }}
            onKeyDown={keys}
            onPaste={(e) => {
              if (e.clipboardData.files.length) {
                e.preventDefault()
                void add([...e.clipboardData.files])
              }
            }}
          />
          {p.children}
          {p.busy ? (
            <button
              className="ch-send ch-stop"
              disabled={p.stopping}
              onClick={p.interrupt}
              aria-label={t('停止')}
            >
              <i />
            </button>
          ) : (
            <button
              className="ch-send"
              disabled={disabled}
              onClick={() => void send()}
              aria-label={t('发送')}
            >
              <ArrowUp size={18} strokeWidth={2.5} />
            </button>
          )}
        </div>
      </div>
    </>
  )
}
