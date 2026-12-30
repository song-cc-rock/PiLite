import { useEffect, useMemo, useRef, useState } from 'react'
import CodeMirror, { EditorView } from '@uiw/react-codemirror'
import { javascript } from '@codemirror/lang-javascript'
import { json } from '@codemirror/lang-json'
import { markdown } from '@codemirror/lang-markdown'
import Markdown from 'react-markdown'
import gfm from 'remark-gfm'
import { Icon } from './Icon'
import { t } from './i18n'
import { base, kind, notify, relative, request, Tool, useNotices } from './workspaceShared'

type Props = { root: string; path: string; onClose: () => void }
type Snapshot = { text?: string; image?: string; size: number }
type Draft = { snapshot: Snapshot; value: string }
type Mode = 'source' | 'preview' | 'patch'
// Parent navigation may unmount a document without a close request. Keep only
// unsaved drafts, keyed by project and path, and never silently discard them.
const drafts = new Map<string, Draft>()
const saving = new Set<string>()
export function hasPendingFiles() {
  return drafts.size > 0 || saving.size > 0
}
const keyOf = (root: string, path: string) => `${root}\0${path}`
let pending = ''
export function openMode(root: string, path: string, diff: boolean) {
  pending = diff ? keyOf(root, path) : ''
  notify(root, { action: 'open', path, diff })
}
export function canMove(root: string, path: string) {
  const prefix = keyOf(root, path).toLowerCase()
  return ![...drafts.keys(), ...saving].some(
    (key) => key.toLowerCase() === prefix || key.toLowerCase().startsWith(prefix + '/'),
  )
}
const normalize = (text: string) => text.replace(/^\uFEFF/, '').replace(/\r\n?/g, '\n')
function restore(value: string, original: string) {
  const bom = original.startsWith('\uFEFF') ? '\uFEFF' : ''
  const eol = original.match(/\r\n|\n|\r/)?.[0] ?? '\n'
  return bom + value.replaceAll('\n', eol)
}
function extensions(path: string, wrap: boolean) {
  const type = kind(path)
  const language = ['typescript', 'javascript', 'tsx', 'jsx'].includes(type)
    ? javascript({ typescript: type === 'tsx' || type === 'typescript', jsx: type.endsWith('x') })
    : type === 'json'
      ? json()
      : type === 'markdown'
        ? markdown()
        : null
  return [...(language ? [language] : []), ...(wrap ? [EditorView.lineWrapping] : [])]
}
function bytes(size: number) {
  return size < 1024
    ? `${size} B`
    : size < 1048576
      ? `${(size / 1024).toFixed(1)} KB`
      : `${(size / 1048576).toFixed(1)} MB`
}
export function FilePane({ root, path, onClose }: Props) {
  const rel = relative(root, path)
  return <Document key={keyOf(root, rel)} root={root} path={rel} onClose={onClose} />
}
function Document({ root, path, onClose }: Props) {
  const id = keyOf(root, path)
  const [doc, setDoc] = useState<Snapshot>()
  const [value, setValue] = useState('')
  const [editing, setEditing] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [mode, setMode] = useState<Mode>('source')
  const [wrap, setWrap] = useState(false)
  const [patch, setPatch] = useState<string | null>()
  const [recheck, setRecheck] = useState(0)
  const [confirm, setConfirm] = useState(false)
  const [copy, setCopy] = useState('')
  const requested = useRef(pending === id)
  const source = useMemo(() => normalize(doc?.text ?? ''), [doc])
  const dirty = value !== source
  const isText = doc?.text !== undefined
  const preview = isText && kind(path) === 'markdown' && (doc?.size ?? 0) <= 128 * 1024
  const plugins = useMemo(() => extensions(path, wrap), [path, wrap])
  const lines = useMemo(() => value.split('\n').length, [value])
  useNotices(root, (n) => {
    if (n.action === 'removed' && n.path && (n.path === path || path.startsWith(n.path + '/'))) onClose()
    if (n.action === 'open' && n.path === path) {
      requested.current = !!n.diff
      if (n.diff && patch) setMode('patch')
      else if (!n.diff && doc) setMode(preview && !editing ? 'preview' : 'source')
    }
  })
  useEffect(() => {
    let live = true
    if (pending === id) pending = ''
    const draft = drafts.get(id)
    if (draft) {
      setDoc(draft.snapshot)
      setValue(draft.value)
      setEditing(true)
      requested.current = false
    } else {
      request<Snapshot>(root, { op: 'read', path }).then(
        (data) => {
          if (!live) return
          setDoc(data)
          setValue(normalize(data.text ?? ''))
          if (kind(path) === 'markdown' && data.size <= 128 * 1024)
            setMode((m) => (m === 'patch' ? m : 'preview'))
        },
        (e) => {
          if (live) setError(String(e))
        },
      )
    }
    return () => {
      live = false
    }
  }, [root, path, id])
  useEffect(() => {
    let live = true
    request<string | null>(root, { op: 'patch', path }).then(
      (diff) => {
        if (!live) return
        setPatch(diff)
        if (diff && requested.current) setMode('patch')
        if (!diff) setMode((m) => (m === 'patch' ? 'source' : m))
        requested.current = false
      },
      (e) => {
        if (live && requested.current) setError(String(e))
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
    if (text === source) drafts.delete(id)
    else drafts.set(id, { snapshot: doc, value: text })
    setValue(text)
  }
  async function save(close = false) {
    if (!doc || doc.text === undefined || !dirty || saving.has(id)) return
    const text = restore(value, doc.text)
    setBusy(true)
    saving.add(id)
    setError('')
    try {
      await request(root, { op: 'save', path, original: doc.text, text })
      drafts.delete(id)
      setDoc({ text, size: new TextEncoder().encode(text).length })
      setRecheck((n) => n + 1)
      notify(root, { action: 'refresh' })
      if (close) onClose()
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
  const file = base(path)
  return (
    <section
      className="ws-document"
      onKeyDownCapture={(e) => {
        if (!e.ctrlKey && !e.metaKey) return
        if (e.key.toLowerCase() === 's') {
          e.preventDefault()
          void save()
        }
        if (e.key.toLowerCase() === 'w') {
          e.preventDefault()
          close()
        }
      }}
    >
      <div className="ws-heading">
        <Icon name={kind(path)} size={14} />
        <span title={path}>{file}</span>
        {dirty && <b title={t('有未保存的修改')}>*</b>}
        <Tool name="close" label="关闭" click={close} disabled={busy} />
      </div>
      <div className="ws-docbar">
        <span title={path}>{path}</span>
        {isText && (patch || preview) && (
          <button aria-pressed={mode === 'source'} onClick={() => setMode('source')}>
            {t('源码')}
          </button>
        )}
        {preview && (
          <button aria-pressed={mode === 'preview'} onClick={() => setMode('preview')}>
            {t('预览')}
          </button>
        )}
        {patch && (
          <button aria-pressed={mode === 'patch'} onClick={() => setMode('patch')}>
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
                setEditing(true)
                setMode('source')
                requested.current = false
              }}
            />
          ))}
        <Tool name="mention" label="引用文件" click={() => notify(root, { action: 'mention', path })} />
        {isText && mode === 'source' && (
          <Tool name="wrap" label="自动换行" active={wrap} click={() => setWrap(!wrap)} />
        )}
        {doc && (
          <Tool
            name="download"
            label="另存为副本"
            disabled={!canCopy}
            click={() => {
              const i = file.lastIndexOf('.') > 0 ? file.lastIndexOf('.') : file.length
              setCopy(file.slice(0, i) + '-copy' + file.slice(i))
            }}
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
      {copy && (
        <form
          className="ws-edit"
          onSubmit={(e) => {
            e.preventDefault()
            if (!canCopy) return
            setBusy(true)
            request(root, { op: 'copy', path, name: copy })
              .then(
                () => {
                  setCopy('')
                  notify(root, { action: 'refresh' })
                },
                (e) => setError(String(e)),
              )
              .finally(() => setBusy(false))
          }}
        >
          <input
            autoFocus
            required
            defaultValue={copy}
            onChange={(e) => setCopy(e.target.value)}
            onFocus={(e) => e.target.select()}
          />
          <button disabled={!canCopy}>{t('另存为副本')}</button>
          <button type="button" onClick={() => setCopy('')}>
            {t('取消')}
          </button>
        </form>
      )}
      {error && !(mode === 'patch' && !doc && patch) && (
        <div className="ws-info ws-danger">
          {t(error)}
          {doc && <Tool name="close" label="关闭" click={() => setError('')} />}
        </div>
      )}
      {isText && (
        <div className="ws-code" hidden={mode !== 'source'}>
          <CodeMirror
            height="100%"
            value={value}
            extensions={plugins}
            editable={editing && !busy}
            readOnly={!editing || busy}
            basicSetup={{ highlightActiveLine: editing, foldGutter: false }}
            onChange={change}
          />
        </div>
      )}
      {mode === 'patch' && patch && <Patch text={patch} />}
      {mode === 'preview' && (
        <article className="ws-article">
          <Markdown
            remarkPlugins={[gfm]}
            components={{
              a: ({ children }) => <span>{children}</span>,
              img: ({ alt }) => <span>{alt}</span>,
            }}
          >
            {value}
          </Markdown>
        </article>
      )}
      {mode === 'source' && doc?.image && (
        <div className="ws-image">
          <img src={doc.image} alt={file} onError={() => setError('无法读取图片')} />
        </div>
      )}
      {!doc && !error && mode !== 'patch' && <div className="ws-info">{t('正在读取…')}</div>}
      {doc && (
        <footer>
          {kind(path)} · {isText && `${lines} lines · `}
          {bytes(doc.size)}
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
