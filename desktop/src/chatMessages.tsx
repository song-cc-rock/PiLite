import { memo, useState, type ReactNode } from 'react'
import Markdown from 'react-markdown'
import gfm from 'remark-gfm'
import hljs from 'highlight.js/lib/common'
import powershell from 'highlight.js/lib/languages/powershell'
import { Icon } from './Icon'
import { t } from './i18n'
import type { Settings } from './types'

export interface Picture {
  type: 'image'
  mimeType: string
  data: string
}
interface Usage {
  input: number
  output: number
  cacheRead: number
  cacheWrite: number
  total?: number
  cost?: { total: number }
}
export interface Stats {
  tokens: Usage
  cost: number
  userMessages: number
  assistantMessages: number
  totalMessages: number
  toolResults: number
  toolCalls: number
  contextUsage?: { percent: number; tokens: number; contextWindow: number }
}
interface Call {
  id: string
  name: string
  input: string
}
export interface Message {
  role: 'user' | 'assistant' | 'toolResult' | 'hint'
  text: string
  timestamp?: number
  durationMs?: number
  original?: string
  pictures?: Picture[]
  calls?: Call[]
  summaries?: string[]
  usage?: Usage
  error?: string
  callId?: string
  name?: string
}
export function toolInput(args: any): string {
  if (args?.agent && args.task) return `${args.agent} · ${args.task}`
  return String(args?.command ?? args?.path ?? args?.pattern ?? args?.query ?? args?.url ?? '')
}
const limit = (s: string, length: number) => (s.length > length ? s.slice(0, length) + '…' : s)
const unescapeLabel = (s: string) =>
  s
    .replaceAll('&quot;', '"')
    .replaceAll('&lt;', '<')
    .replaceAll('&gt;', '>')
    .replaceAll('&apos;', "'")
    .replaceAll('&amp;', '&')
export function compactQuotes(prompt: string) {
  return prompt
    .replace(
      /^<file source="PiLite" name="([^"\r\n]+)">\r?\n[^<]*\n<\/file>\r?$/gm,
      (_, name) => `${t('附件')} · ${unescapeLabel(name)}`,
    )
    .replace(
      /^<session-reference source="PiLite" title="([^"\n]*)" id="[^"\r\n]{1,768}">\r?\n[^<]*\n<\/session-reference>\r?$/gm,
      (_, title) => `${t('引用')} · ${unescapeLabel(title)}`,
    )
}
export function userMessage(prompt: string, pictures: Picture[], timestamp = Date.now()): Message {
  const text = compactQuotes(prompt)
  const original = prompt.split(
    /(?:^|\r?\n\r?\n)(?:<file source="PiLite" name="|<session-reference source="PiLite" title="|本地附件：@)/,
  )[0]
  return { role: 'user', text, original, pictures, timestamp }
}
// Keep the public representation only. Never render or retain raw thinking or signatures.
export function parseMessage(raw: any): Message | undefined {
  const { role, content, timestamp, durationMs } = raw
  const parts: any[] = Array.isArray(content) ? content : []
  let text =
    typeof content === 'string'
      ? content
      : parts
          .flatMap((p) =>
            p.type === 'text' ? [p.text] : p.type === 'image' && role !== 'user' ? [`［${t('图片')}］`] : [],
          )
          .join('\n')
  if (role === 'user')
    return userMessage(
      text,
      parts.filter(
        (p) =>
          p.type === 'image' &&
          typeof p.data === 'string' &&
          p.data.length <= 27962032 &&
          /^image\/(png|jpeg|gif|webp)$/.test(p.mimeType),
      ),
      timestamp,
    )
  if (role === 'toolResult') {
    if (raw.toolName === 'Agent' && Array.isArray(raw.details?.trace) && raw.details.trace.length)
      text += '\n\n' + raw.details.trace.join('\n')
    return {
      role,
      timestamp,
      durationMs,
      text: limit(text, 32768),
      callId: raw.toolCallId,
      name: raw.toolName,
      error: raw.isError ? t('（未完成）') : undefined,
    }
  }
  if (role !== 'assistant') return
  const summaries: string[] = [],
    calls: Call[] = []
  for (const p of parts) {
    if (p.type === 'toolCall')
      calls.push({ id: p.id, name: p.name, input: limit(toolInput(p.arguments), 16384) })
    if (
      p.type !== 'thinking' ||
      p.redacted ||
      typeof p.thinkingSignature !== 'string' ||
      !p.thinkingSignature.startsWith('{')
    )
      continue
    try {
      const sig = JSON.parse(p.thinkingSignature)
      if (sig.type === 'reasoning' && Array.isArray(sig.summary))
        for (const item of sig.summary)
          if (item.type === 'summary_text' && typeof item.text === 'string' && item.text)
            summaries.push(item.text)
    } catch {
      /* opaque provider signature */
    }
  }
  return {
    role,
    text,
    timestamp,
    durationMs,
    calls,
    summaries,
    usage: raw.usage,
    error: raw.stopReason === 'error' ? raw.errorMessage || t('模型未返回结果') : undefined,
  }
}
export function branch(data: any): Message[] {
  const history: Message[] = []
  let leaf = data.leafId
  for (let i = data.entries.length - 1; leaf && i >= 0; i--) {
    const entry = data.entries[i]
    if (entry.id !== leaf) continue
    leaf = entry.parentId
    const message = entry.message && parseMessage(entry.message)
    if (message) history.push(message)
  }
  return history.reverse()
}
export function Copy({ text, plain = false }: { text: string; plain?: boolean }) {
  const [label, set] = useState('复制')
  return (
    <button
      className="ch-copy"
      onClick={async () => {
        try {
          await navigator.clipboard.writeText(text)
          set('已复制')
        } catch {
          set('剪贴板正忙，请重试。')
        }
        setTimeout(() => set('复制'), 1500)
      }}
    >
      {!plain && <Icon name="copy" size={12} />}
      {t(label)}
    </button>
  )
}
function linkTarget(raw: string): string {
  try {
    if (/^https?:\/\//i.test(raw)) {
      const url = new URL(raw)
      return url.username || url.password ? '' : url.href
    }
    const path = decodeURIComponent(raw.replace(/^file:\/\/\//i, '').replace(/#.*$|:\d+(?::\d+)?$/, ''))
      .replaceAll('\\', '/')
      .replace(/^\/(?=[a-z]:\/)/i, '')
    if (
      /^\/|[\x00-\x1f<>|"?*]|(?:^|\/)(?:con|nul|aux|prn|com[1-9]|lpt[1-9]) *(?:\.|\/|$)/i.test(path) ||
      path.replace(/^[a-z]:\//i, '').includes(':')
    )
      return ''
    return path
  } catch {
    return ''
  }
}
hljs.registerLanguage('powershell', powershell)
// Only explicit, known grammars on bounded, settled blocks. Never inject raw markdown.
const CodeBlock = memo(function CodeBlock({ source, language }: { source: string; language: string }) {
  let html: string | undefined
  if (language && source.length <= 32768 && hljs.getLanguage(language)) {
    try {
      html = hljs.highlight(source, { language, ignoreIllegals: true }).value
    } catch {
      /* plain text fallback */
    }
  }
  return (
    <div className="ch-code">
      {html === undefined ? <pre>{source}</pre> : <pre dangerouslySetInnerHTML={{ __html: html }} />}
      <Copy plain text={source} />
    </div>
  )
})
const plugins = [gfm]
export const Answer = memo(function Answer({
  text,
  open,
  streaming = false,
}: {
  text: string
  streaming?: boolean
  open: (path: string) => void
}) {
  function link(href: string, label: ReactNode) {
    if (!href) return label
    if (/^https?:\/\//i.test(href))
      return (
        <a href={href} title={href} target="_blank" rel="noopener noreferrer">
          {label}
        </a>
      )
    return (
      <a
        href="#"
        title={href}
        onClick={(e) => {
          e.preventDefault()
          open(href)
        }}
      >
        {label}
      </a>
    )
  }
  return (
    <div className="ch-md">
      <Markdown
        remarkPlugins={plugins}
        urlTransform={linkTarget}
        components={{
          img: ({ alt }) => <>{alt}</>,
          a: ({ href, children }) => <>{link(href || '', children)}</>,
          code: ({ children }) => {
            const value = String(children),
              body = <code>{children}</code>
            return !value.includes('\n') &&
              /^(?:https?:\/\/|\S*[\\/]\S+\.\w{1,12}$|\S+\.(?:md|cs|csproj|js|ts|json|py|xaml|txt|html|css|yml)(?:#L\d+|:\d+)?$)/i.test(
                value,
              ) ? (
              <>{link(linkTarget(value), body)}</>
            ) : (
              body
            )
          },
          pre: ({ node }) => {
            const code = node?.children[0],
              content = code?.type === 'element' && code.children[0]
            const source = content && content.type === 'text' ? content.value.replace(/\n$/, '') : ''
            const classes = code?.type === 'element' ? code.properties.className : null
            const language = streaming
              ? ''
              : /\blanguage-([\w#+.-]+)/i.exec(String(classes))?.[1]?.toLowerCase() || ''
            return <CodeBlock source={source} language={language} />
          },
          table: ({ children }) => (
            <div className="ch-table">
              <table>{children}</table>
            </div>
          ),
        }}
      >
        {text}
      </Markdown>
    </div>
  )
})
export function PictureView({ picture }: { picture: Picture }) {
  const [zoom, set] = useState(false)
  const src = `data:${picture.mimeType};base64,${picture.data}`
  return (
    <>
      <button onClick={() => set(true)} title={t('预览')}>
        <img alt={t('图片')} src={src} />
      </button>
      {zoom && (
        <dialog
          className="ch-zoom"
          ref={(el) => {
            if (el && !el.open) el.showModal()
          }}
          onClose={() => set(false)}
          onClick={(e) => e.currentTarget.close()}
        >
          <img alt={t('图片')} src={src} />
        </dialog>
      )}
    </>
  )
}
function Time({ ms }: { ms?: number }) {
  if (!ms) return null
  const d = new Date(ms),
    now = new Date(),
    en = t('复制') === 'Copy'
  const date =
    d.toDateString() === now.toDateString()
      ? ''
      : d.toLocaleDateString(en ? 'en-US' : 'zh-CN', {
          day: 'numeric',
          month: en ? 'short' : 'long',
          year: d.getFullYear() === now.getFullYear() ? undefined : 'numeric',
        }) + ' '
  return (
    <time title={d.toLocaleString()}>
      {date}
      {d.toTimeString().slice(0, 5)}
    </time>
  )
}
const count = (n: number) =>
  n >= 1e6 ? (n / 1e6).toFixed(1) + 'M' : n >= 1000 ? (n / 1000).toFixed(n >= 10000 ? 0 : 1) + 'k' : String(n)
const duration = (ms: number) =>
  ms >= 60000
    ? `${Math.floor(ms / 60000)}m ${Math.floor(ms / 1000) % 60}s`
    : ms >= 1000
      ? `${Math.round(ms / 100) / 10}s`
      : `${Math.round(ms)}ms`
export const fmt = (s: string, n: number | string) => t(s).replace('{0}', String(n))
export function Metrics({
  settings: s,
  usage: u,
  stats,
}: {
  settings: Settings
  usage?: Usage
  stats?: Stats
}) {
  if (!u) return null
  const cost = stats?.cost ?? u.cost?.total ?? 0,
    ctx = stats?.contextUsage
  return (
    <>
      {s.showInput && <span title={`${t('输入')} ${u.input}`}>↑{count(u.input)}</span>}
      {s.showOutput && <span title={`${t('输出')} ${u.output}`}>↓{count(u.output)}</span>}
      {s.showCache && u.cacheRead > 0 && (
        <span title={`${t('缓存读取')} ${u.cacheRead}`}>
          {stats ? '↻' : 'R'}
          {count(u.cacheRead)}
        </span>
      )}
      {s.showCache && u.cacheWrite > 0 && (
        <span title={`${t('缓存写入')} ${u.cacheWrite}`}>W{count(u.cacheWrite)}</span>
      )}
      {s.showCost && cost > 0 && (
        <span title={t('估算费用')}>
          {stats && cost < 0.01 ? '<$0.01' : '$' + cost.toFixed(stats ? 2 : 4)}
        </span>
      )}
      {s.showContext && ctx?.percent != null && (
        <span
          title={t('上下文')}
          style={{
            color: ctx.percent > 90 ? 'var(--danger)' : ctx.percent > 70 ? 'var(--warning)' : undefined,
          }}
        >
          <Icon name="context" size={12} />
          {Math.round(ctx.percent)}% / {count(ctx.contextWindow)}
        </span>
      )}
    </>
  )
}
export function UsagePanel({ stats: s }: { stats: Stats }) {
  const u = s.tokens,
    c = s.contextUsage
  const rows: [string, number | string][] = [
    ['输入', u.input],
    ['输出', u.output],
    ['缓存读取', u.cacheRead],
    ['缓存写入', u.cacheWrite],
    ['总词元数', u.total ?? 0],
    ['估算费用', '$' + s.cost.toFixed(4)],
  ]
  if (c?.tokens != null)
    rows.push(['上下文', `${c.tokens.toLocaleString()} / ${c.contextWindow.toLocaleString()}`])
  rows.push(['用户消息', s.userMessages], ['助手消息', s.assistantMessages], ['工具结果', s.toolResults])
  return (
    <div className="ch-stats">
      <strong>{t('会话统计')}</strong>
      {rows.map(([label, value]) => (
        <div key={label}>
          {t(label)}
          <span>{value?.toLocaleString()}</span>
        </div>
      ))}
      {fmt('{0} 条消息', s.totalMessages)} · {fmt('{0} 次工具调用', s.toolCalls)}
    </div>
  )
}
function Detail({
  input,
  result,
  ms,
  expanded,
}: {
  input: string
  result?: Message
  ms?: number
  expanded: boolean
}) {
  const [show, set] = useState(expanded)
  return (
    <div className={`ch-detail ${result ? (result.error ? 'failed' : 'ok') : ''}`}>
      <button aria-expanded={show} onClick={() => set(!show)}>
        {result ? (
          <b>
            {result.name}
            {result.error}
          </b>
        ) : (
          <Icon name="lightbulb" size={14} />
        )}
        <span className="ch-truncate">{limit(input, 320)}</span>
        {ms != null && duration(ms)}
        <Icon name="chevDown" size={14} />
      </button>
      {show && (
        <>
          {input && <pre>{input}</pre>}
          {result && <pre>{result.text || t('无输出')}</pre>}
        </>
      )}
    </div>
  )
}
interface Step {
  message: Message
  results: Message[]
}
function Steps({
  items,
  settings: s,
  start,
  last,
  open,
}: {
  items: Step[]
  settings: Settings
  start?: number
  last?: Message
  open: (path: string) => void
}) {
  const [show, set] = useState(!!s.expandSteps)
  const calls = items.reduce((n, i) => n + (i.message.calls?.length || i.results.length), 0)
  const cost = items.reduce(
    (n, i) => n + (i.message.calls?.length ? i.message.usage?.cost?.total || 0 : 0),
    0,
  )
  const elapsed =
    start && last?.timestamp && last.durationMs != null ? last.timestamp + last.durationMs - start : -1
  return (
    <>
      <button className="ch-steps" aria-expanded={show} onClick={() => set(!show)}>
        <Icon name={show ? 'chevDown' : 'chevRight'} size={14} />
        {[
          fmt('{0} 条消息', items.length),
          calls ? fmt('{0} 次工具调用', calls) : '',
          elapsed >= 0 ? fmt('耗时 {0}', duration(elapsed)) : '',
          s.showCost && cost > 0 ? '$' + cost.toFixed(4) : '',
        ]
          .filter(Boolean)
          .join(' · ')}
      </button>
      {show &&
        items.map(({ message: m, results }, i) => (
          <div key={i}>
            {m.summaries?.map((text, j) => (
              <Detail key={j} input={text} ms={m.durationMs} expanded={!!s.expandThinking} />
            ))}
            {!!m.calls?.length && m.text && <Answer text={m.text} open={open} />}
            {results.map((r, j) => (
              <Detail
                key={'r' + j}
                input={m.calls?.find((c) => c.id === r.callId)?.input || ''}
                result={r}
                ms={r.durationMs}
                expanded={!!s.expandThinking}
              />
            ))}
            {!!m.calls?.length && (
              <div className="ch-foot">
                <Metrics settings={s} usage={m.usage} />
              </div>
            )}
          </div>
        ))}
    </>
  )
}
export const Transcript = memo(function Transcript({
  messages,
  start,
  settings,
  open,
}: {
  messages: Message[]
  start: number
  settings: Settings
  open: (path: string) => void
}) {
  const rows: ReactNode[] = []
  let steps: Step[] = [],
    timestamp: number | undefined,
    last: Message | undefined,
    group = start
  function flush() {
    if (steps.length)
      rows.push(
        <Steps
          key={'steps' + group}
          items={steps}
          start={timestamp}
          last={last}
          settings={settings}
          open={open}
        />,
      )
    steps = []
  }
  for (let i = start; i < messages.length; i++) {
    const m = messages[i]
    if (m.role === 'user') {
      flush()
      timestamp = m.timestamp
      group = i
      last = undefined
      rows.push(
        <div key={i}>
          <div className="ch-bubble">
            {m.pictures?.map((p, j) => (
              <PictureView key={j} picture={p} />
            ))}
            {m.text && <div>{m.text}</div>}
          </div>
          <div className="ch-foot user">
            {m.text && <Copy text={m.text} />}
            <Time ms={m.timestamp} />
          </div>
        </div>,
      )
    } else if (m.role === 'toolResult') {
      if (!steps.length) steps.push({ message: { role: 'assistant', text: '' }, results: [] })
      steps[steps.length - 1].results.push(m)
    } else if (m.role === 'hint')
      rows.push(
        <div key={i} className="ch-status">
          {m.text}
        </div>,
      )
    else {
      last = m
      if (m.calls?.length || m.summaries?.length) steps.push({ message: m, results: [] })
      if (!m.calls?.length && m.text) {
        flush()
        group = i + 1
        rows.push(
          <div key={i}>
            <Answer text={m.text} open={open} />
            <div className="ch-foot">
              <Metrics settings={settings} usage={m.usage} />
              <Copy text={m.text} />
              <Time ms={m.timestamp} />
            </div>
          </div>,
        )
      }
      if (m.error) {
        flush()
        rows.push(
          <div className="ch-error" key={'error' + i}>
            {m.error}
          </div>,
        )
      }
    }
  }
  flush()
  return rows
})
