import hljs from 'highlight.js/lib/common'
import powershell from 'highlight.js/lib/languages/powershell'

hljs.registerLanguage('powershell', powershell)

// Only load and compile the common grammars for settled, bounded code blocks.
export default function HighlightedCode({ source, language }: { source: string; language: string }) {
  if (hljs.getLanguage(language)) {
    try {
      const html = hljs.highlight(source, { language, ignoreIllegals: true }).value
      return <code dangerouslySetInnerHTML={{ __html: html }} />
    } catch {
      /* plain text fallback */
    }
  }
  return <code>{source}</code>
}
