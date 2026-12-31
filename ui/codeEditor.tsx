import { useLayoutEffect, useMemo, useState, type ComponentProps } from 'react'
import CodeMirror, { EditorView } from '@uiw/react-codemirror'
import { javascript } from '@codemirror/lang-javascript'
import { json } from '@codemirror/lang-json'
import { markdown } from '@codemirror/lang-markdown'
import type { Position } from './linkTarget'
import { css } from '@codemirror/lang-css'
import { html } from '@codemirror/lang-html'
import { python } from '@codemirror/lang-python'
import { rust } from '@codemirror/lang-rust'
import { yaml } from '@codemirror/lang-yaml'
import { HighlightStyle, StreamLanguage, syntaxHighlighting } from '@codemirror/language'
import { tags } from '@lezer/highlight'
import { c, cpp, csharp, java, kotlin } from '@codemirror/legacy-modes/mode/clike'
import { go } from '@codemirror/legacy-modes/mode/go'
import { shell } from '@codemirror/legacy-modes/mode/shell'
import { powerShell } from '@codemirror/legacy-modes/mode/powershell'
import { toml } from '@codemirror/legacy-modes/mode/toml'
import { standardSQL } from '@codemirror/legacy-modes/mode/sql'

const colors = syntaxHighlighting(HighlightStyle.define([
  { tag: [tags.keyword, tags.modifier, tags.operatorKeyword], color: 'light-dark(#a62650, #ff89a1)' },
  { tag: [tags.string, tags.regexp, tags.url], color: 'light-dark(#13663c, #94d9a8)' },
  { tag: [tags.number, tags.bool, tags.null, tags.atom], color: 'light-dark(#97500d, #ffbb78)' },
  { tag: [tags.propertyName, tags.attributeName, tags.heading], color: 'light-dark(#075aac, #86c4ff)' },
  { tag: [tags.function(tags.variableName), tags.typeName, tags.tagName], color: 'light-dark(#7344b5, #c7a8ff)' },
  { tag: tags.comment, color: 'var(--muted)', fontStyle: 'italic' },
]))
const streams = new Map(Object.entries({
  c, h: c, cpp, cc: cpp, cxx: cpp, hpp: cpp, cs: csharp, java, kt: kotlin, go, toml,
  sql: standardSQL, sh: shell, bash: shell, zsh: shell, ps1: powerShell, psm1: powerShell,
}))
// Syntax is independent of the file icon (npmLock, config, etc.).
export function editorLanguage(path: string) {
  const ext = path.split('.').pop()!.toLowerCase()
  if (/^(?:[cm]?[jt]s|[jt]sx)$/.test(ext))
    return javascript({ typescript: ext.includes('t'), jsx: ext.endsWith('x') })
  if (['json', 'jsonc', 'jsonl'].includes(ext)) return json()
  if (['md', 'markdown'].includes(ext)) return markdown()
  if (['html', 'htm', 'vue', 'svelte'].includes(ext)) return html()
  if (['css', 'scss', 'less'].includes(ext)) return css()
  if (['yml', 'yaml'].includes(ext)) return yaml()
  if (['py', 'pyi'].includes(ext)) return python()
  if (ext === 'rs') return rust()
  const parser = streams.get(ext)
  return parser ? StreamLanguage.define(parser) : []
}
function extensions(path: string, wrap: boolean) {
  return [colors, editorLanguage(path), wrap ? EditorView.lineWrapping : []]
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
