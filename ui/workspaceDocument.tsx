import { CodeEditor } from './linkPreview'
import { LinkBase, linkComponents, linkTransform } from './markdownLinks'
import { parseLink, resolveLink, type Position } from './linkTarget'
import { memo, Suspense, useEffect, useMemo, useRef, useState } from 'react'
import type { Components } from 'react-markdown'
import { Markdown } from './Markdown'
import { t } from './i18n'
import { base, notify, relative, request, Tool, useNotices } from './workspaceShared'

type Props = {
  root: string
  path: string
  onClose: () => void
  confirmOnOpen?: boolean
  renderTabs?: (close: () => void, dirty: boolean, busy: boolean) => React.ReactNode
}
type Snapshot = { text?: string; image?: string; size: number }
type Draft = { snapshot: Snapshot; value: string }
type Mode = 'source' | 'preview' | 'patch'
// Parent navigation may unmount a document without a close request. Keep only
// unsaved drafts, keyed by project and path, and never silently discard them.
const drafts = new Map<string, Draft>()
const saving = new Map<string, Promise<unknown>>()
export function hasPendingFiles() {
  return drafts.size > 0 || saving.size > 0
}
const keyOf = (root: string, path: string) => `${root}\0${path}`
let pending = ''
let jump: { id: string; position: Position } | undefined
export function openMode(root: string, path: string, diff: boolean, position?: Position) {
  jump = position && { id: keyOf(root, path), position }
  pending = diff ? keyOf(root, path) : ''
  notify(root, { action: 'open', path, diff })
}
export function canMove(root: string, path: string) {
  const prefix = keyOf(root, path).toLowerCase()
  return ![...drafts.keys(), ...saving.keys()].some(
    (key) => key.toLowerCase() === prefix || key.toLowerCase().startsWith(prefix + '/'),
  )
}
const normalize = (text: string) => text.replace(/^\uFEFF/, '').replace(/\r\n?/g, '\n')
function restore(value: string, original: string) {
  const bom = original.startsWith('\uFEFF') ? '\uFEFF' : ''
  const eol = original.match(/\r\n|\n|\r/)?.[0] ?? '\n'
  return bom + value.replaceAll('\n', eol)
}
function markdownPreview(path: string, size: number) {
  return /\.(md|markdown)$/i.test(path) && size <= 128 * 1024
}
async function checkImage(src: string) {
  const image = new Image()
  await new Promise<void>((resolve, reject) => {
    image.onload = () => resolve()
    image.onerror = () => reject('无法读取图片')
    image.src = src
  })
  if (image.naturalWidth * image.naturalHeight > 32_000_000) throw '图片分辨率过高。'
}
async function readImage(root: string, path: string) {
  const { image, text } = await request<Snapshot>(root, { op: 'read', path })
  // SVG is editable text in the workspace. Use it only as an isolated image,
  // never insert its markup into the document.
  const src = /\.svg$/i.test(path) && text
    ? `data:image/svg+xml;charset=utf-8,${encodeURIComponent(text)}`
    : image
  if (!src?.startsWith('data:image/')) return
  await checkImage(src)
  return src
}
function articleLinks(root: string, document: string) {
  // Only the file preview can request images. Pass a checked project-relative
  // path to our renderer, never a Markdown URL to the webview's network stack.
  function urlTransform(url: string, key: string) {
    if (key !== 'src') return linkTransform(url, key)
    const target = parseLink(url.split(/[?#]/, 1)[0])
    if (!target || !('path' in target) || !/\.(png|jpe?g|gif|webp|bmp|ico|tiff|svg)$/i.test(target.path)) return ''
    return resolveLink(root, document, target.path)?.relative ?? ''
  }
  const images = new Map<string, Promise<string | undefined>>()
  const components: Components = {
    ...linkComponents,
    img: function InlineImage({ src, alt, title }) {
      const ref = useRef<HTMLSpanElement>(null)
      const [image, setImage] = useState<string>()
      useEffect(() => {
        if (typeof src !== 'string' || !src) return
        let live = true
        const load = () => {
          if (!images.has(src)) images.set(src, readImage(root, src).catch(() => undefined))
          void images.get(src)!.then((data) => { if (live) setImage(data) })
        }
        // Avoid reading a whole gallery of large files when opening a README.
        const observer = typeof IntersectionObserver === 'undefined' ? null : new IntersectionObserver(([entry]) => {
          if (!entry.isIntersecting) return
          observer?.disconnect()
          load()
        }, { rootMargin: '300px' })
        if (observer) observer.observe(ref.current!)
        else load()
        return () => { live = false; observer?.disconnect() }
      }, [src])
      return <span ref={ref}>{image ? <img src={image} alt={alt} data-tip={title} /> : alt}</span>
    },
  }
  return { urlTransform, components }
}
const Article = memo(function Article({ root, path, text }: { root: string; path: string; text: string }) {
  const links = useMemo(() => articleLinks(root, path), [root, path])
  return (
    <article className="ws-article">
      <LinkBase.Provider value={{ root, document: path }}>
        <Markdown {...links}>{text}</Markdown>
      </LinkBase.Provider>
    </article>
  )
})
function fileType(path: string) {
  const ext = base(path).split('.').pop()!.toLowerCase()
  const aliases: Record<string, string> = {
    md: 'markdown',
    cs: 'csharp',
    ts: 'typescript',
    js: 'javascript',
    yml: 'yaml',
  }
  return base(path).includes('.') ? (Object.hasOwn(aliases, ext) ? aliases[ext] : ext) : 'text'
}
function bytes(size: number) {
  return size < 1024
    ? `${size} B`
    : size < 1048576
      ? `${(size / 1024).toFixed(1)} KB`
      : `${(size / 1048576).toFixed(1)} MB`
}
export function hasFileDraft(root: string, path: string) {
  return drafts.has(keyOf(root, relative(root, path)))
}
export function FilePane(props: Props) {
  const rel = relative(props.root, props.path)
  return <Document key={keyOf(props.root, rel)} {...props} path={rel} />
}
function Document({ root, path, onClose, renderTabs, confirmOnOpen }: Props) {
  const id = keyOf(root, path)
  const [position, setPosition] = useState(jump?.id === id ? jump.position : undefined)
  const [location, setLocation] = useState('')
  const [doc, setDoc] = useState<Snapshot>()
  const [value, setValue] = useState('')
  const [editing, setEditing] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [mode, setMode] = useState<Mode>(pending === id ? 'patch' : 'source')
  const [wrap, setWrap] = useState(false)
  const [patch, setPatch] = useState<string | null>()
  const [recheck, setRecheck] = useState(0)
  const [confirm, setConfirm] = useState(false)
  const mounted = useRef(false)
  const [patchError, setPatchError] = useState('')
  const source = useMemo(() => normalize(doc?.text ?? ''), [doc])
  const dirty = value !== source
  const isText = doc?.text !== undefined
  const preview = doc?.text !== undefined && markdownPreview(path, doc.size)
  const lines = useMemo(() => {
    let count = 1
    for (let i = value.indexOf('\n'); i !== -1; i = value.indexOf('\n', i + 1)) count++
    return count
  }, [value])
  useNotices(root, (n) => {
    if (n.action === 'removed' && n.path && (n.path === path || path.startsWith(n.path + '/'))) onClose()
    if (n.action === 'open' && n.path === path) {
      const next = jump?.id === id ? jump.position : undefined
      setPosition(next)
      setLocation('')
      if (n.diff) {
        pending = ''
        setRecheck((n) => n + 1)
        setMode('patch')
      } else setMode(!next && preview && !editing ? 'preview' : 'source')
    }
  })
  useEffect(() => {
    let live = true
    if (pending === id) pending = ''
    mounted.current = true
    async function load() {
      // Reopening during a save must not restore a stale draft, or let the
      // previous pane delete edits made in its replacement.
      const inFlight = saving.get(id)
      if (inFlight) {
        try {
          await inFlight
        } catch (e) {
          if (live) setError(String(e))
        }
        if (!live) return
      }
      const draft = drafts.get(id)
      if (draft) {
        setDoc(draft.snapshot)
        setValue(draft.value)
        setConfirm(!!confirmOnOpen)
        setEditing(true)
        return
      }
      try {
        const data = await request<Snapshot>(root, { op: 'read', path })
        if (!live) return
        if (data.image) {
          await checkImage(data.image)
          if (!live) return
        }
        setDoc(data)
        setValue(normalize(data.text ?? ''))
        if (jump?.id !== id && markdownPreview(path, data.size)) setMode((m) => (m === 'patch' ? m : 'preview'))
      } catch (e) {
        if (live) setError(String(e))
      }
    }
    void load()
    return () => {
      mounted.current = false
      live = false
    }
  }, [root, path, id])
  useEffect(() => {
    let live = true
    setPatch(undefined)
    setPatchError('')
    request<string | null>(root, { op: 'patch', path }).then(
      (diff) => {
        if (!live) return
        setPatch(diff)
      },
      (e) => {
        if (live) setPatchError(String(e))
      },
    )
    return () => {
      live = false
    }
  }, [root, path, recheck])
  useEffect(() => {
    if (!dirty) return
    const prevent = (e: BeforeUnloadEvent) => {
      e.preventDefault()
      e.returnValue = true
    }
    window.addEventListener('beforeunload', prevent)
    return () => window.removeEventListener('beforeunload', prevent)
  }, [dirty])
  function change(text: string) {
    if (!doc || !editing || busy) return
    if (text === source) setConfirm(false)
    if (text === source) drafts.delete(id)
    else drafts.set(id, { snapshot: doc, value: text })
    setValue(text)
  }
  async function save(close = false) {
    if (!doc || doc.text === undefined || !dirty || busy || saving.has(id)) return
    const text = restore(value, doc.text)
    setBusy(true)
    setError('')
    try {
      const write = request(root, { op: 'save', path, original: doc.text, text })
      saving.set(id, write)
      await write
      drafts.delete(id)
      const size = new TextEncoder().encode(text).length
      setDoc({ text, size })
      setRecheck((n) => n + 1)
      notify(root, { action: 'refresh' })
      if (!markdownPreview(path, size)) setMode((m) => (m === 'preview' ? 'source' : m))
      if (close && mounted.current) onClose()
    } catch (e) {
      setError(String(e))
      setConfirm(false)
    } finally {
      setBusy(false)
      saving.delete(id)
    }
  }
  function close() {
    if (busy) return
    if (dirty) setConfirm(true)
    else onClose()
  }
  const canCopy = !!doc && !dirty && !busy
  async function saveCopy() {
    if (!doc || !canCopy) return
    setError('')
    setBusy(true)
    try {
      // Export what is on screen, not a possibly newer version on disk.
      const snapshot = doc.text !== undefined ? { text: doc.text } : { image: doc.image!.split(',')[1] }
      if (await request<boolean>(root, { op: 'copy', path, snapshot })) notify(root, { action: 'refresh' })
    } catch (e) {
      setError(String(e))
    } finally {
      setBusy(false)
    }
  }
  const file = base(path)
  return (
    <section
      className="ws-document"
      onKeyDownCapture={(e) => {
        if (!e.ctrlKey && !e.metaKey) return
        if (!e.shiftKey && !e.altKey && e.key.toLowerCase() === 's') {
          e.preventDefault()
          void save()
        }
        if (e.key.toLowerCase() === 'w') {
          e.preventDefault()
          close()
        }
      }}
    >
      {renderTabs?.(close, dirty, busy)}
      <div className="ws-docbar">
        <span data-tip={path}>{path}</span>
        {doc && (patch || preview || mode === 'patch') && (
          <button aria-pressed={mode === 'source'} onClick={() => setMode('source')}>
            {t(isText ? '源码' : '预览')}
          </button>
        )}
        {preview && (
          <button aria-pressed={mode === 'preview'} onClick={() => setMode('preview')}>
            {t('预览')}
          </button>
        )}
        {(patch || mode === 'patch') && (
          <button
            aria-pressed={mode === 'patch'}
            onClick={() => {
              setMode('patch')
              setRecheck((n) => n + 1)
            }}
          >
            {t('变更')}
          </button>
        )}
        {isText &&
          (editing ? (
            <Tool name="save" label="保存 (Ctrl+S)" disabled={busy || !dirty} click={() => void save()} />
          ) : (
            <Tool
              name="edit"
              label="编辑"
              click={() => {
                setLocation('')
                setEditing(true)
                setMode('source')
              }}
            />
          ))}
        {doc && (
          <Tool name="mention" label="引用文件" click={() => notify(root, { action: 'mention', path })} />
        )}
        {isText && mode === 'source' && (
          <Tool name="wrap" label="自动换行" active={wrap} click={() => setWrap(!wrap)} />
        )}
        {doc && (
          <Tool
            name="download"
            label={dirty ? '请先保存修改，再另存为副本。' : '另存为副本'}
            disabled={!canCopy}
            click={() => void saveCopy()}
          />
        )}
      </div>
      {confirm && (
        <div className="ws-edit">
          <span>{t('有未保存的修改')}</span>
          <button disabled={busy} onClick={() => void save(true)}>
            {t('保存')}
          </button>
          <button
            disabled={busy}
            onClick={() => {
              drafts.delete(id)
              onClose()
            }}
          >
            {t('不保存')}
          </button>
          <button disabled={busy} autoFocus onClick={() => setConfirm(false)}>
            {t('取消')}
          </button>
        </div>
      )}
      {error && !(mode === 'patch' && !doc) && (
        <div className="ws-info ws-danger">
          {t(error)}
          {doc && <Tool name="close" label="关闭" click={() => setError('')} />}
        </div>
      )}
      {isText && (
        <div className="ws-code" hidden={mode !== 'source'}>
          <Suspense fallback={<div className="ws-info">{t('正在读取…')}</div>}>
            <CodeEditor
              path={path}
              wrap={wrap}
              position={mode === 'source' ? position : undefined}
              onLocate={(location) => {
                setLocation(location)
                if (jump?.id === id) jump = undefined
                setPosition(undefined)
              }}
              autoFocus={editing}
              height="100%"
              value={value}
              editable={editing && !busy}
              readOnly={!editing || busy}
              basicSetup={{ highlightActiveLine: editing || !!location, foldGutter: false }}
              onChange={change}
            />
          </Suspense>
        </div>
      )}
      {mode === 'patch' &&
        (patch ? (
          <Patch text={patch} />
        ) : (
          <div className="ws-info">
            {t(patchError || (patch === undefined ? '正在读取…' : '没有文件变更'))}
          </div>
        ))}
      {mode === 'preview' && <Article root={root} path={path} text={value} />}
      {mode === 'source' && doc?.image && (
        <div className="ws-image">
          <img src={doc.image} alt={file} />
        </div>
      )}
      {!doc && !error && mode !== 'patch' && <div className="ws-info">{t('正在读取…')}</div>}
      {doc && (
        <footer>
          {fileType(path)} · {isText && `${lines} lines · `}
          {bytes(doc.size)}
          {mode === 'source' && location && ` · ${location}`}
        </footer>
      )}
    </section>
  )
}
function Patch({ text }: { text: string }) {
  // Group adjacent lines to avoid a DOM node for each line in large patches.
  const blocks: { style: string; rows: string[] }[] = []
  for (const line of text.split('\n')) {
    const style = line.startsWith('+')
      ? 'add'
      : line.startsWith('-')
        ? 'del'
        : line.startsWith('@@')
          ? 'hunk'
          : ''
    if (blocks.at(-1)?.style !== style) blocks.push({ style, rows: [] })
    blocks[blocks.length - 1].rows.push(line)
  }
  return (
    <pre className="ws-patch">
      {blocks.map((block, i) => (
        <span key={i} className={block.style}>
          {block.rows.join('\n') + '\n'}
        </span>
      ))}
    </pre>
  )
}
