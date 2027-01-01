import { linkComponents, linkTransform } from './markdownLinks'
import { lazy, memo, Suspense, useState, type ReactNode } from 'react'
import type { Components } from 'react-markdown'
import { Markdown } from './Markdown'
import type { Root, Element } from 'hast'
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
  contextUsage?: { percent: number | null; tokens: number | null; contextWindow: number } | null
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
// Pi appends a separate paragraph of model-only image hints to the persisted prompt.
function displayPrompt(text: string, imageCount: number) {
  if (!imageCount) return text
  const split = text.lastIndexOf('\n\n')
  const hints = text.slice(split < 0 ? 0 : split + 2).split('\n')
  const dimensions = /^\[Image: original \d+[x×]\d+, displayed at \d+[x×]\d+\. Multiply coordinates by \d+\.\d{2} to map to original image\.\]$/
  const conversion = /^\[Image converted from image\/[\w.+-]+ to image\/[\w.+-]+\.\]$/
  if (hints.length > 2 * imageCount || !hints.every((line) => dimensions.test(line) || conversion.test(line))) return text
  return split < 0 ? '' : text.slice(0, split)
}

// Keep the public representation only. Never render or retain raw thinking or signatures.
export function parseMessage(raw: any): Message | undefined {
  const { role, content, timestamp, durationMs } = raw
  const parts: any[] = Array.isArray(content) ? content.filter((p) => p && !p.redacted) : []
  let text =
    typeof content === 'string'
      ? content
      : parts
          .flatMap((p) =>
            p.type === 'text' && typeof p.text === 'string'
              ? [p.text]
              : p.type === 'image' && role !== 'user' ? [`［${t('图片')}］`] : [],
          )
          .join('\n')
  if (role === 'user') {
    const pictures = parts.filter(
      (p) =>
        p.type === 'image' &&
        typeof p.data === 'string' &&
        p.data.length <= 27962032 &&
        /^image\/(png|jpeg|gif|webp)$/.test(p.mimeType),
    )
    return userMessage(displayPrompt(text, pictures.length), pictures, timestamp)
  }
  if (role === 'toolResult') {
    if (raw.toolName === 'Agent' && Array.isArray(raw.details?.trace)) {
      const trace = raw.details.trace.filter((line: unknown) => typeof line === 'string')
      if (trace.length) text += '\n\n' + trace.join('\n')
    }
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
      typeof p.thinkingSignature !== 'string' ||
      !p.thinkingSignature.startsWith('{')
    )
      continue
    try {
      const sig = JSON.parse(p.thinkingSignature)
      if (sig.type === 'reasoning' && !sig.redacted && Array.isArray(sig.summary))
        for (const item of sig.summary)
          if (item?.type === 'summary_text' && !item.redacted && typeof item.text === 'string' && item.text)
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
const HighlightedCode = lazy(() => import('./HighlightedCode'))
const CodeBlock = memo(function CodeBlock({ source, language }: { source: string; language: string }) {
  const plain = <code>{source}</code>
  return (
    <div className="ch-code">
      <pre>{language && source.length <= 32768 ? (
        <Suspense fallback={plain}><HighlightedCode source={source} language={language} /></Suspense>
      ) : plain}</pre>
      <Copy plain text={source} />
    </div>
  )
})
// Copy rendered text rather than the browser's HTML selection (which includes layout).
export function selectedChatText(container: HTMLElement | null) {
  const selection = window.getSelection()
  if (!container || !selection?.rangeCount || selection.isCollapsed) return
  const range = selection.getRangeAt(0)
  if (!container.contains(range.commonAncestorContainer)) return
  const element = (node: Node) => node instanceof Element ? node : node.parentElement
  let text = selection.toString()
  if (range.commonAncestorContainer.nodeType !== Node.TEXT_NODE) {
    const fragment = range.cloneContents()
    const controls = fragment.querySelectorAll('button, .ch-detail, .ch-foot, .ch-gallery')
    if (controls.length) {
      controls.forEach((node) => node.remove())
      // innerText preserves paragraph breaks and table separators only in a rendered tree.
      const copy = document.createElement('div')
      copy.style.cssText = 'position:fixed;left:-200vw;white-space:pre-wrap;pointer-events:none'
      copy.append(fragment)
      document.body.append(copy)
      text = copy.innerText
      copy.remove()
    }
  }
  if (!element(range.startContainer)?.closest('pre, code')) text = text.trimStart()
  if (!element(range.endContainer)?.closest('pre, code')) text = text.trimEnd()
  return text
}

// Only inline text runs participate in selection, never the full-width Markdown blocks.
// Leave code nodes intact for syntax highlighting and inline file links.
function textRuns(node: Root | Element) {
  for (const [index, child] of node.children.entries()) {
    if (child.type === 'element') {
      if (child.tagName !== 'pre' && child.tagName !== 'code') textRuns(child)
    } else if (child.type === 'text' && child.value.trim()) {
      node.children[index] = {
        type: 'element', tagName: 'span', properties: { className: ['ch-text'] }, children: [child],
      }
    }
  }
}
const rehypePlugins = [() => textRuns]
// Stable renderer identities preserve horizontal scroll and copy state across stream chunks.
function markdownComponents(streaming: boolean): Components {
  return {
    ...linkComponents,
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
  }
}
const liveComponents = markdownComponents(true)
const finalComponents = markdownComponents(false)

// Reparse only the growing tail of long prose. Cut before an unindented
// paragraph/heading, not inside code, a table, or between list items. References
// and raw HTML can affect distant blocks, so keep those documents together.
// The final answer always gets a single, authoritative GFM parse.
function liveBlocks(text: string) {
  if (text.length < 2048 || text.includes(']:') || /^ {0,3}</m.test(text)) return [text]
  const blocks: string[] = []
  let start = 0, fence = ''
  for (const match of text.matchAll(/^ {0,3}(`{3,}|~{3,})([^\r\n]*)|(?:\r?\n){2}(?=[\p{L}#])/gmu)) {
    const [, marker, info] = match
    if (marker) {
      if (fence) {
        if (marker.startsWith(fence) && !info.trim()) fence = ''
      } else if (marker[0] !== '`' || !info.includes('`')) fence = marker
    } else if (!fence && match.index - start >= 2048) {
      const end = match.index + match[0].length
      blocks.push(text.slice(start, end))
      start = end
    }
  }
  blocks.push(text.slice(start))
  return blocks
}
export const Answer = memo(function Answer({
  text,
  streaming = false,
}: {
  text: string
  streaming?: boolean
}) {
  return (
    <div className="ch-md">
      {(streaming ? liveBlocks(text) : [text]).map((block, index) => (
        <Markdown key={index} rehypePlugins={rehypePlugins} urlTransform={linkTransform}
          components={streaming ? liveComponents : finalComponents}>
          {block}
        </Markdown>
      ))}
    </div>
  )
})
// Only interpret fences in prompts. Paths, HTML and other Markdown stay literal.
const UserText = memo(function UserText({ text }: { text: string }) {
  const plain = <div><span className="ch-text">{text}</span></div>
  if (!text.includes('```') && !text.includes('~~~')) return plain
  const lines = text.split(/\r?\n/)
  const blocks: ReactNode[] = []
  let start = 0, fence = ''
  function append(from: number, to: number) {
    if (!fence) {
      // The gap between blocks replaces blank lines next to a fence.
      while (from < to && !lines[from].trim()) from++
      while (from < to && !lines[to - 1].trim()) to--
      if (from === to) return
    }
    const body = lines.slice(from, to).join('\n')
    blocks.push(fence ? <pre key={from}><code>{body}</code></pre> : <div key={from}><span className="ch-text">{body}</span></div>)
  }
  for (const [i, line] of lines.entries()) {
    const match = /^ {0,3}(`{3,}|~{3,})(.*)$/.exec(line)
    if (!match) continue
    const [, marker, info] = match
    if (fence) {
      if (!marker.startsWith(fence) || info.trim()) continue
    } else if (i === lines.length - 1 || (marker[0] === '`' && info.includes('`'))) continue
    append(start, i)
    fence = fence ? '' : marker
    start = i + 1
  }
  if (!start) return plain
  append(start, lines.length)
  return <div className="ch-user-text">{blocks}</div>
})
export const PictureView = memo(function PictureView({ picture }: { picture: Picture }) {
  const [zoom, set] = useState(false)
  const src = `data:${picture.mimeType};base64,${picture.data}`
  return (
    <>
      <button onClick={() => set(true)} data-tip={t('预览')}>
        <img alt={t('图片')} src={src} loading="lazy" decoding="async" />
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
})
function Time({ ms }: { ms?: number }) {
  if (ms == null || !Number.isFinite(ms)) return null
  const d = new Date(ms),
    now = new Date(),
    en = t('复制') === 'Copy'
  if (Number.isNaN(d.getTime())) return null
  const date =
    d.toDateString() === now.toDateString()
      ? ''
      : d.toLocaleDateString(en ? 'en-US' : 'zh-CN', {
          day: 'numeric',
          month: en ? 'short' : 'long',
          year: d.getFullYear() === now.getFullYear() ? undefined : 'numeric',
        }) + ' '
  return (
    <time dateTime={d.toISOString()} data-tip={d.toLocaleString()}>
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
const totalTokens = (u: Usage) => u.total ?? u.input + u.output + u.cacheRead + u.cacheWrite
function messageCost(cost: number, detailed = false) {
  if (cost > 0 && cost < 0.0001) return '<$0.0001'
  return '$' + (detailed
    ? cost.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 4, useGrouping: false })
    : cost.toFixed(4))
}
export function Metrics({
  settings: s,
  usage: u,
  stats,
}: {
  settings: Settings
  usage?: Usage
  stats?: Stats
}) {
  if (!u || (stats && !stats.totalMessages && !totalTokens(u))) return null
  const cost = stats?.cost ?? u.cost?.total ?? 0,
    ctx = stats?.contextUsage
  return (
    <>
      {s.showInput && <span data-tip={`${t('输入')} ${u.input}`}>↑{count(u.input)}</span>}
      {s.showOutput && <span data-tip={`${t('输出')} ${u.output}`}>↓{count(u.output)}</span>}
      {s.showCache && u.cacheRead > 0 && (
        <span data-tip={`${t('缓存读取')} ${u.cacheRead}`}>
          {stats ? '↻' : 'R'}
          {count(u.cacheRead)}
        </span>
      )}
      {s.showCache && u.cacheWrite > 0 && (
        <span data-tip={`${t('缓存写入')} ${u.cacheWrite}`}>W{count(u.cacheWrite)}</span>
      )}
      {s.showCost && cost > 0 && (
        <span data-tip={`${t('估算费用')} $${cost}`}>
          {stats ? (cost < 0.01 ? '<$0.01' : '$' + cost.toFixed(2)) : messageCost(cost)}
        </span>
      )}
      {s.showContext && ctx?.tokens != null && ctx.percent != null && (
        <span
          data-tip={`${t('上下文')} ${ctx.tokens} / ${ctx.contextWindow}`}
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
    ['总词元数', totalTokens(u)],
    ['估算费用', messageCost(s.cost, true)],
  ]
  if (c?.tokens != null)
    rows.push([
      '上下文',
      `${c.tokens.toLocaleString()} / ${c.contextWindow.toLocaleString()}` +
        (c.percent == null ? '' : ` (${Math.round(c.percent)}%)`),
    ])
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
            {result.name || t('工具')}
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
  results: { result: Message; input: string }[]
}
function Steps({
  items,
  settings: s,
  start,
  last,
}: {
  items: Step[]
  settings: Settings
  start?: number
  last?: Message
}) {
  // Mount details lazily, but keep individual disclosures when the group is reopened.
  const [show, set] = useState<boolean | undefined>(s.expandSteps ? true : undefined)
  const calls = items.reduce((n, i) => n + (i.message.calls?.length || i.results.length), 0)
  const cost = items.reduce(
    (n, i) => n + (i.message.calls?.length ? i.message.usage?.cost?.total || 0 : 0),
    0,
  )
  const elapsed =
    start != null && last?.timestamp != null && last.durationMs != null
      ? last.timestamp + last.durationMs - start
      : -1
  return (
    <>
      <button className="ch-steps" aria-expanded={!!show} onClick={() => set(!show)}>
        <Icon name={show ? 'chevDown' : 'chevRight'} size={14} />
        {[
          fmt('{0} 条消息', items.length),
          calls ? fmt('{0} 次工具调用', calls) : '',
          elapsed >= 0 ? fmt('耗时 {0}', duration(elapsed)) : '',
          s.showCost && cost > 0 ? messageCost(cost) : '',
        ]
          .filter(Boolean)
          .join(' · ')}
      </button>
      {show !== undefined &&
        items.map(({ message: m, results }, i) => (
          <div key={i} hidden={!show}>
            {m.summaries?.map((text, j) => (
              <Detail key={j} input={text} ms={m.durationMs} expanded={!!s.expandThinking} />
            ))}
            {!!m.calls?.length && m.text && <Answer text={m.text} />}
            {results.map(({ result: r, input }, j) => (
              <Detail
                key={'r' + j}
                input={input}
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
}: {
  messages: Message[]
  start: number
  settings: Settings
}) {
  const rows: ReactNode[] = []
  // Results may arrive after a later model request. Never infer ownership by position.
  const pending = new Map<string, { step: Step; call: Call }>()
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
        />,
      )
    steps = []
    pending.clear()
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
            {!!m.pictures?.length && (
              <div className="ch-gallery">
                {m.pictures.map((p, j) => <PictureView key={j} picture={p} />)}
              </div>
            )}
            {m.text && <UserText text={m.text} />}
          </div>
          <div className="ch-foot user">
            {m.text && <Copy text={m.text} />}
            <Time ms={m.timestamp} />
          </div>
        </div>,
      )
    } else if (m.role === 'toolResult') {
      const match = m.callId ? pending.get(m.callId) : undefined
      if (match) {
        pending.delete(match.call.id)
        match.step.results.push({
          input: match.call.input,
          result: { ...m, name: m.name || match.call.name },
        })
      } else {
        // A paged transcript can start partway through a batch of tools.
        if (steps.at(-1)?.message.role !== 'toolResult') steps.push({ message: m, results: [] })
        steps.at(-1)!.results.push({ input: '', result: m })
      }
    } else if (m.role === 'hint')
      rows.push(
        <div key={i} className="ch-status">
          <span className="ch-text">{m.text}</span>
        </div>,
      )
    else {
      last = m
      if (m.calls?.length || m.summaries?.length) {
        const step: Step = { message: m, results: [] }
        steps.push(step)
        for (const call of m.calls ?? []) if (call.id) pending.set(call.id, { step, call })
      }
      if (!m.calls?.length && m.text) {
        flush()
        group = i + 1
        rows.push(
          <div key={i}>
            <Answer text={m.text} />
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
            <span className="ch-text">{m.error}</span>
          </div>,
        )
      }
    }
  }
  flush()
  return rows
})
