import { useLayoutEffect, useMemo, useState, type ComponentProps } from 'react'
import CodeMirror, { EditorView } from '@uiw/react-codemirror'
import { javascript } from '@codemirror/lang-javascript'
import { json } from '@codemirror/lang-json'
import { markdown } from '@codemirror/lang-markdown'
import type { Position } from './linkTarget'
import { kind } from './workspaceShared'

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
function locateEditor(editor: EditorView, { line, column }: Position) {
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
type Props = ComponentProps<typeof CodeMirror> & {
  path?: string
  wrap?: boolean
  position?: Position
  onLocate?: (location: string) => void
}
export default function CodeEditor({ path = '', wrap = false, position, onLocate, ...props }: Props) {
  const [editor, setEditor] = useState<EditorView>()
  const plugins = useMemo(() => extensions(path, wrap), [path, wrap])
  useLayoutEffect(() => {
    if (!position || !editor) return
    const location = locateEditor(editor, position)
    onLocate?.(location)
  }, [position?.line, position?.column, editor, onLocate])
  return <CodeMirror {...props} onCreateEditor={setEditor} extensions={plugins} />
}
