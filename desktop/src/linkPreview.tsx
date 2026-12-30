import { useState } from 'react'
import { createPortal } from 'react-dom'
import CodeMirror, { EditorView } from '@uiw/react-codemirror'
import { t } from './i18n'
import type { Position } from './linkTarget'
import { base } from './workspaceShared'

export function locateEditor(editor: EditorView, { line, column }: Position) {
  if (!line) return ''
  const doc = editor.state.doc
  const row = doc.line(Math.min(doc.lines, line))
  const anchor = Math.min(row.to, row.from + Math.max(0, column - 1))
  editor.dispatch({
    selection: { anchor },
    effects: EditorView.scrollIntoView(anchor, { y: 'center' }),
  })
  return `${row.number}:${anchor - row.from + 1}`
}

// The native workspace can only read approved projects. Outside it, require
// a user-selected File; never send an external path as an IPC root, execute
// it, or create an editable tab. The browser exposes only the selected name.
export function LinkPreview({ path, position, close }: {
  path: string
  position: Position
  close: () => void
}) {
  const [text, setText] = useState<string>()
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  async function preview(file: File) {
    setBusy(true)
    setError('')
    try {
      if (file.name.toLowerCase() !== base(path).toLowerCase()) throw t('未找到匹配的文件')
      if (file.size > 2 * 1024 * 1024) throw t('文件过大')
      const content = new TextDecoder('utf-8', { fatal: true }).decode(await file.arrayBuffer())
      if (content.includes('\0')) throw t('无法打开链接')
      setText(content.replace(/\r\n?/g, '\n'))
    } catch (e) {
      setError(String(e))
    } finally {
      setBusy(false)
    }
  }
  return createPortal(
    <dialog
      ref={(node) => {
        if (node && !node.open) node.showModal()
      }}
      onCancel={close}
      style={{
        background: 'var(--surface)',
        color: 'var(--ink)',
        border: '1px solid var(--line)',
        borderRadius: 8,
        width: 'min(720px, 85vw)',
        overflowWrap: 'anywhere',
      }}
    >
      {text === undefined ? (
        <>
          <strong>{t('此路径位于当前工作区之外，是否继续？')}</strong>
          <p>{path}</p>
          <label>
            {t('选择本地文件…')} · {t('预览')} (UTF-8, ≤ 2 MB){' '}
            <input
              type="file"
              disabled={busy}
              onChange={(e) => {
                const file = e.target.files?.[0]
                if (file) void preview(file)
                e.target.value = ''
              }}
            />
          </label>
          {error && <p role="alert">{error}</p>}
        </>
      ) : (
        <>
          <strong>{t('预览')} · {base(path)}</strong>
          <CodeMirror
            height="55vh"
            value={text}
            readOnly
            editable={false}
            onCreateEditor={(editor) => locateEditor(editor, position)}
          />
        </>
      )}
      <button type="button" onClick={close}>{t(text === undefined ? '取消' : '关闭')}</button>
    </dialog>,
    document.body,
  )
}
