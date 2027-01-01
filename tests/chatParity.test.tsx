// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { Answer, Metrics, parseMessage, selectedChatText, Transcript, UsagePanel, type Stats } from '../ui/chatMessages'
import { ChatRuntime } from '../ui/chatRuntime'
import { rpc, subscribe } from '../ui/rpc'
import type { Settings } from '../ui/types'

vi.mock('../ui/rpc', () => ({ rpc: vi.fn(), subscribe: vi.fn(), stop: async () => {} }))
const settings = {
  theme: '', face: '', mono: '', language: '', size: 14, width: 600, tools: [], webTools: [], approval: 'ask',
  showInput: true, showOutput: true, showCache: true, showCost: true, showContext: true,
} satisfies Settings
const tokens = { input: 1200, output: 100, cacheRead: 500, cacheWrite: 50 }
const stats: Stats = {
  tokens, cost: 0.0032, contextUsage: { tokens: 9500, contextWindow: 10000, percent: 95 },
  userMessages: 1, assistantMessages: 3, toolResults: 2, totalMessages: 6, toolCalls: 2,
}
const copy = vi.fn(async (_: string) => {})
beforeEach(() => {
  document.documentElement.lang = 'zh-CN'
  Object.defineProperty(navigator, 'clipboard', { value: { writeText: copy }, configurable: true })
})
afterEach(() => {
  cleanup()
  vi.clearAllMocks()
})

test('chat selection trims prose margins but preserves code indentation and ignores other panels', () => {
  const { container } = render(<div><p>{'  第一行\n第二行  '}</p><pre><code>{'  let n = 1\n'}</code></pre></div>)
  const range = document.createRange()
  const selection = window.getSelection()!
  range.selectNodeContents(container.querySelector('p')!.firstChild!)
  selection.removeAllRanges()
  selection.addRange(range)
  expect(selectedChatText(container)).toBe('第一行\n第二行')
  expect(selectedChatText(container.querySelector('pre'))).toBeUndefined()
  range.selectNodeContents(container.querySelector('code')!.firstChild!)
  expect(selectedChatText(container)).toBe('  let n = 1\n')
  selection.removeAllRanges()
})

test('history hides only the trailing Pi hints on messages with images', () => {
  const image = { type: 'image', mimeType: 'image/png', data: 'AA==' }
  const hint = '[Image: original 2788x1664, displayed at 2000x1194. Multiply coordinates by 1.39 to map to original image.]'
  const text = `这个没对齐\n\n${hint}\n${hint}`
  const raw = { role: 'user', content: [{ type: 'text', text }, image, image] }
  expect(parseMessage(raw)).toMatchObject({ text: '这个没对齐', original: '这个没对齐', pictures: [image, image] })
  expect(raw.content[0]).toEqual({ type: 'text', text })
  expect(parseMessage({ role: 'user', content: text })?.text).toBe(text)
  const prompt = (value: string) => parseMessage({ role: 'user', content: [{ type: 'text', text: value }, image] })
  expect(prompt(`\n\n${hint}`)?.text).toBe('')
  expect(prompt(`${hint}\n\n这是什么意思？`)?.text).toBe(`${hint}\n\n这是什么意思？`)
  expect(prompt(`截图\n\n[Image converted from image/heic to image/png.]\n${hint}`)?.text).toBe('截图')
})

test('user pictures stay in one ordered gallery above the message text', () => {
  const pictures = ['AA==', 'AQ==', 'Ag=='].map((data) => ({ data, mimeType: 'image/png' }))
  const { container } = render(
    <Transcript start={0} settings={settings} messages={[{ role: 'user', pictures, text: '说明' }]} />,
  )
  const gallery = container.querySelector('.ch-bubble > .ch-gallery')!
  expect([...gallery.querySelectorAll('button > img')].map((img) => img.getAttribute('src')))
    .toEqual(pictures.map((p) => `data:image/png;base64,${p.data}`))
  expect(gallery.nextElementSibling?.textContent).toBe('说明')
})

test('user fences preserve code, literal prose and the original prompt for copying', async () => {
  const prose = '请检查 `session`：\n# 保留这行 **原文**'
  const code = 'fn session() {\n    let html = "<b>&</b>";\n\n    run();\n}'
  const text = [prose, '', '```rust', code, '```', '', '还有：', '~~~', '\tend', '~~~'].join('\n').replaceAll('\n', '\r\n')
  const message = parseMessage({ role: 'user', content: text })!
  const { container } = render(<Transcript start={0} settings={settings} messages={[message]} />)
  const bubble = container.querySelector('.ch-bubble')!
  expect([...bubble.querySelectorAll('pre code')].map((el) => el.textContent)).toEqual([code, '\tend'])
  expect(bubble.textContent).toBe(prose + code + '还有：\tend')
  expect(bubble.querySelector('b, strong, h1')).toBeNull()
  fireEvent.click(screen.getByText('复制'))
  await screen.findByText('已复制')
  expect(copy).toHaveBeenCalledWith(text)
})

test('user fences ignore inline markers, respect longer delimiters and handle an unfinished paste', () => {
  const text = '```inline```\n````md\n```js\nx\n```\n````\n```rust\n  fn example() {}'
  const { container } = render(
    <Transcript start={0} settings={settings} messages={[{ role: 'user', text }]} />,
  )
  expect(screen.getByText('```inline```')).toBeTruthy()
  expect([...container.querySelectorAll('.ch-bubble pre')].map((el) => el.textContent))
    .toEqual(['```js\nx\n```', '  fn example() {}'])
})

test('E02: growing Markdown keeps completed scroll containers; settled code and whole answer copy separately', async () => {
  const code = `const html = "<b>&${'x'.repeat(3000)}";`
  const text = [
    '# title', '- **bold** and *italic*', '> quote', '[link](https://example.org) `inline`',
    '| A | B |\n|---|---|\n| one | two |', '```js\n' + code + '\n```', '```unknown\n<open>',
  ].join('\n\n')
  const { container, rerender } = render(<Answer streaming text={text.slice(0, -2)} />)
  await screen.findByRole('heading', { name: 'title' })
  const pre = container.querySelector('pre')!
  const table = container.querySelector('.ch-table')!
  pre.scrollLeft = 85
  rerender(<Answer streaming text={text} />)
  expect(container.querySelector('pre')).toBe(pre)
  expect(pre.scrollLeft).toBe(85)
  expect(container.querySelector('.ch-table')).toBe(table)
  expect(pre.querySelector('.hljs-keyword')).toBeNull()
  const timestamp = new Date(2020, 1, 3, 4, 5).getTime()
  rerender(<Transcript messages={[{ role: 'assistant', text, timestamp }]} start={0} settings={settings} />)
  for (const selector of ['h1', 'ul li strong', 'li em', 'blockquote', 'a', 'code', 'table th', 'table td'])
    expect(container.querySelector(selector), selector).not.toBeNull()
  expect(container.querySelector('time')?.dateTime).toBe(new Date(timestamp).toISOString())
  expect(container.querySelector('time')?.textContent).toContain('04:05')
  await waitFor(() => expect(container.querySelector('pre .hljs-keyword')?.textContent).toBe('const'))
  expect(container.querySelector('pre b')).toBeNull()
  expect([...container.querySelectorAll('pre')].map((p) => p.textContent)).toEqual([code, '<open>'])
  for (const btn of container.querySelectorAll('.ch-copy')) fireEvent.click(btn)
  await screen.findAllByText('已复制')
  expect(copy.mock.calls).toEqual([[code], ['<open>'], [text]])
})

test('long streaming answers preserve nested fences, paragraphs, list numbering and cross-block references', async () => {
  const code = 'first\n\n' + 'x'.repeat(2200) + '\n```\n\nsecond'
  const start = '前言'.repeat(1100) + '\n\n## Example\n\n'
  const text = start + '````js\n' + code + '\n````\n\n1. first\n\n2. second\n\nResult'
  const { container, rerender } = render(<Answer streaming text={text} />)
  await screen.findByRole('heading', { name: 'Example' })
  const pre = container.querySelector('pre')!
  expect(pre.textContent).toBe(code)
  expect(container.querySelectorAll('ol')).toHaveLength(1)
  rerender(<Answer streaming text={text + ' grows'} />)
  expect(container.querySelector('pre')).toBe(pre)
  expect(screen.getByText('Result grows')).toBeTruthy()
  const reference = '[see][target]\n\n' + start + '[target]: https://example.org'
  rerender(<Answer streaming text={reference} />)
  expect(screen.getByRole('link', { name: 'see' })).toBeTruthy()
})

test('E02: oversized known fence stays literal even when settled', async () => {
  const source = 'const x = ' + 'a'.repeat(32768)
  const { container } = render(<Answer text={'```js\n' + source} />)
  await waitFor(() => expect(container.querySelector('pre')).not.toBeNull())
  expect(container.querySelector('pre')?.textContent).toBe(source)
  expect(container.querySelector('pre span')).toBeNull()
})

const call = (id: string, name: string, args: object) => ({ type: 'toolCall', id, name, arguments: args })
const textPart = (text: string) => ({ type: 'text', text })
const usage = (total: number) => ({ ...tokens, cost: { total } })
test('E03: delayed parallel results attach to their own model request, with separate step and answer costs', async () => {
  const messages = [
    { role: 'user', content: 'ask', timestamp: 0 },
    { role: 'assistant', content: [textPart('first'), call('a', 'bash', { command: 'cmd' }),
      call('b', 'read', { path: 'file' })], usage: usage(0.01) },
    { role: 'assistant', content: [textPart('second'), call('c', 'Agent', { agent: 'test', task: 'run' })], usage: usage(0.002) },
    { role: 'toolResult', toolName: 'Agent', toolCallId: 'c', content: 'done', details: { trace: ['line1', 'line2'] } },
    { role: 'toolResult', toolCallId: 'b', content: 'bad', isError: true, durationMs: 45 },
    { role: 'toolResult', toolName: 'bash', toolCallId: 'a', content: '' },
    { role: 'assistant', content: 'answer', usage: usage(0.2), timestamp: 60000, durationMs: 2000 },
  ].map((m) => parseMessage(m)!)
  const view = (s: Settings) => <Transcript start={0} messages={messages} settings={s} />
  const { container, rerender } = render(view(settings))
  const header = screen.getByText('2 条消息 · 3 次工具调用 · 耗时 1m 2s · $0.0120')
  expect(container.querySelector('.ch-detail')).toBeNull()
  fireEvent.click(header)
  expect(container.querySelector('.ch-detail pre')).toBeNull()
  for (const button of container.querySelectorAll('.ch-detail button')) fireEvent.click(button)
  const first = (await screen.findByText('first')).closest('.ch-md')!.parentElement!
  expect(first.querySelector('.failed')?.textContent).toContain('read（未完成）file45ms')
  expect(first.querySelector('.failed pre:last-child')?.textContent).toBe('bad')
  expect(first.querySelector('.ok')?.textContent).toContain('cmd无输出')
  expect(first.querySelector('.ch-foot')?.textContent).toContain('$0.0100')
  expect(screen.getByText('second').closest('.ch-md')!.parentElement?.textContent).toContain('test · rundone\n\nline1\nline2')
  expect(container.textContent).toContain('$0.2000')
  fireEvent.click(header)
  fireEvent.click(header)
  expect(first.querySelector('.failed button')?.getAttribute('aria-expanded')).toBe('true')
  rerender(view({ ...settings, showCost: false }))
  expect(container.textContent).not.toContain('$')
  expect(header.getAttribute('aria-expanded')).toBe('true')
})

test('E03: only explicit public summaries survive parsing; hidden fields never reach DOM or clipboard', async () => {
  const signature = JSON.stringify({ type: 'reasoning', encrypted_content: 'SECRET', summary: [
    { type: 'text', text: 'SECRET' }, { type: 'summary_text', text: 'SECRET', redacted: true },
    { type: 'summary_text', text: 'public' },
  ] })
  const message = parseMessage({ role: 'assistant', content: [
    { type: 'thinking', thinking: 'SECRET', thinkingSignature: signature },
    { type: 'thinking', redacted: true, thinkingSignature: signature },
    { type: 'thinking', thinkingSignature: '{SECRET' }, { ...textPart('SECRET'), redacted: true }, textPart('ok'),
  ] })!
  expect(message.summaries).toEqual(['public'])
  expect(JSON.stringify(message)).not.toContain('SECRET')
  const { container } = render(<Transcript start={0} messages={[message]} settings={{ ...settings, expandSteps: true, expandThinking: true }} />)
  expect(container.querySelector('.ch-detail pre')?.textContent).toBe('public')
  expect(container.innerHTML).not.toContain('SECRET')
  fireEvent.click(screen.getByText('复制'))
  await screen.findByText('已复制')
  expect(copy.mock.calls).toEqual([['ok']])
})

test('E06: per-setting header/footers, full stats independent of visibility, context and total refresh', () => {
  function view(s: Settings, data = stats) {
    return <>
      <header><Metrics settings={s} usage={data.tokens} stats={data} /></header>
      <footer><Metrics settings={s} usage={{ ...data.tokens, cost: { total: data.cost } }} /></footer>
      <UsagePanel stats={data} />
    </>
  }
  const { container, rerender } = render(view(settings))
  const header = container.querySelector('header')!, footer = container.querySelector('footer')!
  expect(header.textContent).toBe('↑1.2k↓100↻500W50<$0.0195% / 10k')
  expect(footer.textContent).toBe('↑1.2k↓100R500W50$0.0032')
  const panel = container.querySelector('.ch-stats')!
  const original = panel.textContent
  for (const value of ['总词元数1,850', '估算费用$0.0032', '上下文9,500 / 10,000 (95%)', '用户消息1', '助手消息3', '工具结果2', '6 条消息 · 2 次工具调用'])
    expect(original).toContain(value)
  for (const [key, fragment] of Object.entries({ showInput: '↑', showOutput: '↓', showCost: '$', showCache: '500', showContext: '%' })) {
    rerender(view({ ...settings, [key]: false }))
    expect(header.textContent).not.toContain(fragment)
    expect(footer.textContent).not.toContain(fragment)
    expect(panel.textContent).toBe(original)
  }
  rerender(view(settings, { ...stats, tokens: { ...tokens, total: 2000 }, contextUsage: null, cost: 0.000001 }))
  expect(header.textContent).not.toContain('%')
  expect(panel.textContent).toContain('总词元数2,000')
  expect(footer.textContent).toContain('<$0.0001')
  rerender(view(settings, { ...stats, tokens: { input: 0, output: 0, cacheRead: 0, cacheWrite: 0 }, cost: 0, totalMessages: 0, contextUsage: null }))
  expect(header.textContent).toBe('')
  expect(footer.textContent).toBe('↑0↓0')
  expect(panel.textContent).toContain('估算费用$0.00')
})

test('non-Mac fresh chats keep their full-access default; existing sessions retain approval settings', () => {
  const props = {
    active: true, settings,
    session: { id: crypto.randomUUID(), root: 'project', title: '', created: 1, updated: 1 },
    onTitle: vi.fn(), onBusy: vi.fn(), onSettings: vi.fn(), onOpenFile: vi.fn(),
  }
  expect(new ChatRuntime({ ...props, welcome: <div /> }).view.approval).toBe('full')
  expect(new ChatRuntime(props).view.approval).toBe('ask')
  const key = `pilite.chat.${props.session.id}.approval`
  localStorage.setItem(key, 'auto')
  expect(new ChatRuntime(props).view.approval).toBe('auto')
  localStorage.removeItem(key)
})

test('E06: /session works with all indicators off; mocked compaction refreshes stats and cache hints obey settings', async () => {
  const options: Settings = {
    ...settings, showInput: false, showOutput: false, showCache: false, showContext: false, showCost: false,
  }
  const chat = new ChatRuntime({
    active: true, settings: options,
    session: { id: crypto.randomUUID(), root: '', title: '', created: 1, updated: 1 },
    onTitle: vi.fn(), onBusy: vi.fn(), onSettings: vi.fn(), onOpenFile: vi.fn(),
  })
  let emit: (payload: object) => void
  vi.mocked(subscribe).mockImplementation((_, listener) => {
    emit = listener
    return vi.fn()
  })
  const model = { provider: 'fake', id: 'mock', name: 'Mock' }
  let current = stats
  vi.mocked(rpc).mockImplementation(async (_, { id, type }) => {
    if (type === 'get_state') emit({ type: 'extension_ui_request', method: 'setStatus', statusKey: 'pilite-approval', statusText: 'ready' })
    if (type === 'compact') {
      current = { ...stats, contextUsage: { tokens: 2000, contextWindow: 10000, percent: 20 } }
      emit({ type: 'compaction_end', reason: 'manual', result: { usage: usage(0.01) } })
    }
    const responses: Record<string, object> = {
      get_state: { model, steeringMode: 'one-at-a-time', followUpMode: 'one-at-a-time' },
      get_entries: { entries: [{ id: '1', message: { role: 'user', content: 'ask' } }], leafId: '1' },
      get_available_models: { models: [model] }, get_session_stats: current,
      compact: { tokensBefore: 9500, estimatedTokensAfter: 2000 },
    }
    emit({ type: 'response', id, command: type, success: true, data: responses[String(type)] })
  })
  const unmount = chat.mount()
  try {
    await expect(chat.submit({ text: '/compact', files: [] })).rejects.toThrow('手动压缩上下文')
    await chat.submit({ text: '/session', files: [] })
    await vi.waitFor(() => expect(chat.view.menu).toBe('stats'))
    expect(chat.view.stats).toEqual(stats)
    function hints() {
      emit({ type: 'extension_ui_request', method: 'setStatus', statusKey: 'pilite-cache-miss', statusText: 'cache miss' })
      emit({ type: 'entry_appended', entry: { type: 'usage', kind: 'cache_warm' } })
    }
    hints()
    expect(chat.view.messages.map((m) => m.text)).toEqual(['ask'])
    await expect(chat.submit({ text: '/compact keep details', files: [] })).rejects.toThrow('手动压缩上下文')
    const commands = () => vi.mocked(rpc).mock.calls.map(([, cmd]) => cmd.type)
    expect(commands()).not.toContain('compact')
    expect(commands()).not.toContain('prompt')
    Object.assign(options, {
      manualCompaction: true, showContext: true, cacheMiss: true, cacheWarm: true, compactionCost: true,
    })
    hints()
    await chat.submit({ text: '/compact keep details', files: [] })
    expect(vi.mocked(rpc).mock.calls.find(([, cmd]) => cmd.type === 'compact')?.[1])
      .toMatchObject({ customInstructions: 'keep details' })
    await vi.waitFor(() => expect(chat.view.stats?.contextUsage?.percent).toBe(20))
    expect(chat.view.messages.map((m) => m.text)).toEqual([
      'ask', 'cache miss', '已预热上下文缓存。', '本次压缩估算费用 $0.0100',
    ])
  } finally {
    unmount()
  }
})
