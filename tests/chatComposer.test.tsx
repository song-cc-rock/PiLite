// @vitest-environment jsdom
import type { ComponentProps } from 'react'
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, expect, test, vi } from 'vitest'
import Chat from '../ui/Chat'
import { EffortMenu } from '../ui/chatEffort'
import { supportedLevels, type ChatRuntime } from '../ui/chatRuntime'
import { Composer, draftFor, DraftSlot, prepare } from '../ui/chatComposer'
import { fileSuggestions } from '../ui/chatInput'
import { parseMessage, userMessage } from '../ui/chatMessages'

const native = vi.hoisted(() => ({ invoke: vi.fn(), open: vi.fn(), listen: vi.fn() }))
vi.mock('@tauri-apps/api/event', () => ({ listen: native.listen }))
vi.mock('@tauri-apps/api/core', async (original) => ({
  ...(await original<object>()),
  invoke: native.invoke,
}))
vi.mock('@tauri-apps/plugin-dialog', () => ({ open: native.open }))

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
  vi.resetAllMocks()
})

test('effort slider skips unsupported levels and previews before committing', () => {
  const model = { provider: 'mock', id: 'test', name: 'Test' }
  expect(supportedLevels({ ...model, reasoning: false })).toEqual(['off'])
  const levels = supportedLevels({ ...model, reasoning: true, thinkingLevelMap: { high: null, xhigh: 'high' } })
  expect(levels).toEqual(['off', 'minimal', 'low', 'medium', 'xhigh'])
  const effort = vi.fn(), resetEffort = vi.fn()
  const chat = { view: { effort: 'medium' }, effort, resetEffort } as unknown as ChatRuntime
  render(<EffortMenu chat={chat} model={model.name} levels={levels} />)
  expect(screen.queryByText(/消耗更多额度/)).toBeNull()
  const slider = screen.getByRole('slider')
  fireEvent.keyDown(slider, { key: 'ArrowRight' })
  expect(screen.getByText('极高')).toBeTruthy()
  expect(screen.getByText(/消耗更多额度/)).toBeTruthy()
  expect(effort).not.toHaveBeenCalled()
  fireEvent.keyDown(slider, { key: 'Enter' })
  expect(effort).toHaveBeenCalledWith('xhigh')
  fireEvent.click(screen.getByRole('button', { name: '恢复默认' }))
  expect(resetEffort).toHaveBeenCalledOnce()
})

type Props = ComponentProps<typeof Composer>
function setup(overrides: Partial<Props> = {}) {
  const session = { id: crypto.randomUUID(), title: '', root: '', created: 1, updated: 1 }
  const slot = new DraftSlot(session, false)
  const submit = vi.fn(async () => true)
  const props: Props = {
    slot,
    submit,
    root: '',
    active: true,
    busy: false,
    stopping: false,
    compacting: false,
    settings: { size: 14, width: 600, face: '', mono: '', theme: '', language: '', tools: [], webTools: [] },
    commands: [],
    messages: [],
    loadCommands: vi.fn(),
    interrupt: vi.fn(),
    error: vi.fn(),
    quoted: vi.fn(),
    children: null,
    ...overrides,
  }
  const ui = render(<Composer {...props} />)
  const el = screen.getByRole('textbox') as HTMLTextAreaElement
  const type = (value: string) => fireEvent.change(el, { target: { value } })
  const key = (key: string, options = {}) => fireEvent.keyDown(el, { key, ...options })
  const pick = (...files: File[]) =>
    fireEvent.change(ui.container.querySelector('input')!, { target: { files } })
  return {
    props,
    slot,
    submit,
    el,
    type,
    key,
    pick,
    update: (patch: Partial<Props>) => ui.rerender(<Composer {...props} {...patch} />),
  }
}

test('typing reuses the composer observer; resize uses live text and ignores height-only feedback', () => {
  const disconnect = vi.fn()
  let observed = 0, resize!: (entries: object[]) => void
  vi.stubGlobal('ResizeObserver', class {
    constructor(callback: typeof resize) { resize = callback; observed++ }
    observe() {}
    disconnect = disconnect
  })
  const { el, type, update } = setup()
  const entry = el.parentElement!
  const measure = vi.fn(() => entry.classList.contains('ch-wrap') ? 60 : 90)
  Object.defineProperty(el, 'scrollHeight', { get: measure })
  Object.defineProperty(el, 'clientHeight', { value: 30 })
  type('long')
  type('long draft')
  expect(observed).toBe(1)
  expect(el.style.height).toBe('60px')
  const notify = (width: number) => resize([{ target: entry, contentRect: { width } }])
  notify(400)
  measure.mockClear()
  notify(400)
  expect(measure).not.toHaveBeenCalled()
  measure.mockReturnValue(30)
  notify(800)
  expect(entry.classList.contains('ch-wrap')).toBe(false)
  expect(el.style.height).toBe('30px')
  update({ active: false })
  expect(disconnect).toHaveBeenCalledOnce()
})

test('busy composer keeps a single stop button and preserves the follow-up draft', () => {
  const { props, type, update, el } = setup({ busy: true })
  type('继续')
  const action = () => el.parentElement!.querySelectorAll('button.ch-send')
  expect(action()).toHaveLength(1)
  fireEvent.click(action()[0])
  expect(props.interrupt).toHaveBeenCalledOnce()
  update({ busy: false })
  expect(action()).toHaveLength(1)
  expect(el.value).toBe('继续')
  expect(action()[0].querySelector('svg')).not.toBeNull()
})

test('macOS Command+Return sends only when modified Enter is selected', async () => {
  vi.spyOn(navigator, 'platform', 'get').mockReturnValue('MacIntel')
  const { props, submit, type, key, update, el } = setup()
  type('hello')
  key('Enter', { metaKey: true })
  expect(submit).not.toHaveBeenCalled()
  update({ settings: { ...props.settings, ctrlEnter: true } })
  key('Enter', { metaKey: true })
  expect(submit).toHaveBeenCalledOnce()
  await waitFor(() => expect(el.value).toBe(''))
})

test('C01 whitespace, IME (including WebKit 229), enter preference, resize, send lock and retry', async () => {
  const { props, slot, submit, el, type, key, update } = setup()
  type('  \n ')
  key('Enter')
  Object.defineProperty(el, 'scrollHeight', { value: 220 })
  fireEvent.compositionStart(el)
  type('输入')
  key('Enter')
  fireEvent.compositionEnd(el)
  key('Enter', { keyCode: 229 })
  key('Enter', { isComposing: true })
  expect(key('Enter', { shiftKey: true })).toBe(true)
  expect(el.style.height).toBe('130px')
  update({ settings: { ...props.settings, ctrlEnter: true } })
  expect(key('Enter')).toBe(true)
  expect(submit).not.toHaveBeenCalled()
  submit.mockRejectedValueOnce(Error('offline'))
  key('Enter', { ctrlKey: true })
  key('Enter', { ctrlKey: true })
  expect(el.readOnly).toBe(true)
  await waitFor(() => expect(slot.value.sending).toBe(false))
  expect(props.error).toHaveBeenCalledWith('offline')
  expect(el.value).toBe('输入')
  expect(submit).toHaveBeenCalledTimes(1)
  update({})
  key('Enter')
  await waitFor(() => expect(el.value).toBe(''))
})

test('send clears text and pictures before acknowledgement and restores both on failure', async () => {
  const { slot, submit, type, pick, key, el } = setup()
  vi.stubGlobal('createImageBitmap', vi.fn().mockResolvedValue({ width: 2, height: 2, close: vi.fn() }))
  pick(file('draft.png', [1]))
  await screen.findByRole('img')
  type('  保留原文  ')
  const original = slot.value.files
  let reject!: (error: Error) => void
  submit.mockReturnValueOnce(new Promise<boolean>((_, fail) => { reject = fail }))
  key('Enter')
  expect(el.value).toBe('')
  expect(screen.queryByRole('img')).toBeNull()
  expect(slot.value.sending).toBe(true)
  expect(draftFor(slot.session, false, true)).toBe(slot)
  await act(async () => reject(Error('offline')))
  expect(el.value).toBe('  保留原文  ')
  expect(slot.value.files).toBe(original)
  expect(screen.getByRole('img')).toBeTruthy()
  key('Enter')
  await waitFor(() => expect(slot.hasDraft).toBe(false))
  expect(el.value).toBe('')
  expect(screen.queryByRole('img')).toBeNull()
})

test('C01/C02 session draft preserves approval and references, recall strips wrappers, restores caret, quote replaces selection', () => {
  const { slot, type, key, el, update } = setup()
  slot.approval = 'ask'
  type('first\nsecond')
  act(() => {
    window.dispatchEvent(
      new CustomEvent('pilite:reference', { detail: { id: 'a', title: 'title', text: 'private' } }),
    )
  })
  expect(draftFor({ ...slot.session, id: 'other' }, false, true).hasDraft).toBe(false)
  const saved = draftFor(slot.session, false, true)
  expect(saved.approval).toBe('ask')
  expect(saved.value.files).toHaveLength(1)
  const message = prepare(saved.value).message.replace('first\nsecond', 'first\r\nsecond')
  expect(message).toContain('private')
  update({ messages: [userMessage(message, []), userMessage('本地附件：@"/tmp/doc"', [])] })
  type('draft\nline')
  expect(key('ArrowUp')).toBe(true)
  el.setSelectionRange(1, 2)
  expect(key('ArrowUp')).toBe(true)
  el.setSelectionRange(2, 2)
  key('ArrowUp')
  expect(el.value).toBe('first\nsecond')
  el.setSelectionRange(1, 1)
  expect(key('ArrowDown')).toBe(true)
  el.setSelectionRange(12, 12)
  key('ArrowDown')
  expect(el.value).toBe('draft\nline')
  expect(el.selectionStart).toBe(2)
  el.setSelectionRange(2, 5)
  update({ quote: '一\r\n二' })
  expect(el.value).toBe('dr> 一\n> 二\n\n\nline')
  expect(el.selectionStart).toBe('dr> 一\n> 二\n\n'.length)
})

test('C03 normalized safe queries, WPF directory exclusions, basename filtering and prefix ranking', async () => {
  const find = (term: string) => fileSuggestions('/repo', term, new AbortController().signal)
  for (const term of ['../a', 'a/..', '\\root', 'C:\\file', 'src/OBJ/', '.git/'])
    expect(await find(term)).toEqual([])
  expect(native.invoke).not.toHaveBeenCalled()
  native.invoke
    .mockResolvedValueOnce([
      { path: 'src/ztest', dir: true },
      { path: 'src/test', dir: true },
    ])
    .mockResolvedValueOnce(
      ['src/test/not', 'src/bin/test', 'src/a/test.md', 'src/b/test.md'].map((path) => ({
        path,
        dir: false,
      })),
    )
  expect(await find('.\\src\\TeSt')).toEqual(['src/test/', 'src/a/test.md', 'src/b/test.md', 'src/ztest/'])
  expect(native.invoke).toHaveBeenLastCalledWith('workspace', {
    root: '/repo',
    request: { op: 'list', path: 'src', hidden: false, query: 'test' },
  })
})

test('C03 quick edits and Escape invalidate pending completion, quoted directories chain, no result does not send', async () => {
  vi.useFakeTimers()
  const { type, key, el, submit } = setup({ root: '/repo' })
  const tick = () =>
    act(async () => {
      await vi.advanceTimersByTimeAsync(80)
    })
  type('test@example.com')
  await tick()
  expect(native.invoke).not.toHaveBeenCalled()
  let resolve!: (rows: unknown[]) => void
  native.invoke.mockResolvedValue([]).mockImplementationOnce(
    () =>
      new Promise((r) => {
        resolve = r
      }),
  )
  type('@old')
  await tick()
  key('Enter')
  type('@new')
  key('Tab')
  key('Escape')
  resolve([{ path: 'old', dir: false }])
  await tick()
  expect(el.value).toBe('@new')
  expect(native.invoke).toHaveBeenCalledTimes(1)
  type('@none')
  key('Enter')
  await tick()
  expect(el.value).toBe('@none')
  expect(submit).not.toHaveBeenCalled()
  native.invoke
    .mockResolvedValueOnce([{ path: '有 空格', dir: true }])
    .mockResolvedValueOnce([{ path: '有 空格/文档.txt', dir: false }])
  type('see @')
  key('Tab')
  await tick()
  expect(el.value).toBe('see @"有 空格/')
  key('Enter')
  await tick()
  expect(el.value).toBe('see @"有 空格/文档.txt" ')
})

test('C03 local picker cancel, native paths normalized for inline references', async () => {
  const { type, key, el } = setup()
  native.open.mockResolvedValueOnce(null).mockResolvedValueOnce('C:\\My files\\输入.txt')
  type('@')
  await act(async () => {
    key('Enter')
  })
  expect(el.value).toBe('@')
  fireEvent.click(el)
  await act(async () => {
    key('Tab')
  })
  expect(el.value).toBe('@"C:/My files/输入.txt" ')
})

// jsdom does not implement createImageBitmap or File.arrayBuffer. Keep the real
// FileReader and provide only metadata so boundary tests don't allocate 20 MiB.
function file(name: string, bytes: number[], size = bytes.length) {
  const f = new File([new Uint8Array(bytes)], name)
  return Object.defineProperties(f, {
    size: { value: size },
    arrayBuffer: { value: async () => new Uint8Array(bytes).buffer },
  })
}

test('C04 picker/drop/paste images: byte and pixel boundaries, corrupt files, remove and image-only submission', async () => {
  const { pick, el, slot, key, props, submit } = setup()
  const close = vi.fn()
  const decode = vi.fn().mockResolvedValue({ width: 8000, height: 4000, close })
  vi.stubGlobal('createImageBitmap', decode)
  pick(file('p.png', [1]), file('j.JPG', [2]))
  await waitFor(() => expect(slot.value.files).toHaveLength(2))
  fireEvent.drop(el, { dataTransfer: { files: [file('a.gif', [3])] } })
  await waitFor(() => expect(slot.value.files).toHaveLength(3))
  const limit = 20 * 1024 * 1024
  fireEvent.paste(el, { clipboardData: { files: [file('b.webp', [4], limit - 3)] } })
  await waitFor(() => expect(screen.getAllByRole('img')).toHaveLength(4))
  expect(prepare(slot.value).images.map((p) => p.mimeType)).toEqual([
    'image/png',
    'image/jpeg',
    'image/gif',
    'image/webp',
  ])
  // jsdom has no native modal UI. Simulate the close event dispatched by Esc.
  const proto = HTMLDialogElement.prototype
  const show = Object.getOwnPropertyDescriptor(proto, 'showModal')
  Object.defineProperty(proto, 'showModal', {
    configurable: true,
    value() {
      this.open = true
    },
  })
  try {
    fireEvent.click(screen.getAllByRole('img')[0])
    const preview = screen.getByRole('dialog')
    expect(preview.querySelector('img')?.src).toBe('data:image/png;base64,AQ==')
    fireEvent(preview, new Event('close'))
    expect(screen.queryByRole('dialog')).toBeNull()
  } finally {
    if (show) Object.defineProperty(proto, 'showModal', show)
    else Reflect.deleteProperty(proto, 'showModal')
  }
  decode.mockResolvedValueOnce({ width: 8000, height: 4001, close }).mockRejectedValueOnce(Error('bad image'))
  pick(
    file('large.png', [1]),
    file('bad.png', [2]),
    file('extra.png', [3]),
    file('tooBig.png', [1], limit + 1),
  )
  await waitFor(() => expect(slot.value.reading).toBe(0))
  expect(props.error).toHaveBeenCalledTimes(4)
  expect(close).toHaveBeenCalledTimes(6)
  fireEvent.click(el.closest('.ch-compose')!.querySelector('.ch-attachments > div > button:last-child')!)
  expect(slot.value.files).toHaveLength(3)
  key('Enter')
  await waitFor(() => expect(slot.hasDraft).toBe(false))
  expect(submit).toHaveBeenCalledWith({ text: '', files: expect.any(Array) })
})

test('C05 UTF-8 exact limit, XML escaping and replay; larger, NUL and invalid files require explicit safe native paths', async () => {
  const { pick, type, slot, props } = setup()
  type('inspect')
  const size = 128 * 1024
  const body = new TextEncoder().encode(`<&>"'${'x'.repeat(size - 5)}`)
  native.open.mockResolvedValueOnce([
    '/tmp/large',
    'C:\\doc\\nul',
    '/tmp/raw',
    'relative',
    '//share/name',
    '\\\\host\\name',
    'C:\\name:stream',
    '/a/../b',
    '/tmp/"x',
    '/a\nb',
  ])
  pick(file('a<>&"\'.txt', [...body]), file('large', [1], size + 1), file('nul', [0]), file('raw', [255]))
  await waitFor(() => expect(slot.value.reading).toBe(0))
  expect(native.open).toHaveBeenCalledWith({
    multiple: true,
    title: expect.stringContaining('large, nul, raw'),
  })
  expect(props.error).toHaveBeenCalledTimes(7)
  const { message } = prepare(slot.value)
  expect(message).toContain('name="a&lt;&gt;&amp;&quot;&apos;.txt">\n&lt;&amp;&gt;&quot;&apos;')
  expect(
    message.endsWith('本地附件：@"/tmp/large"\n\n本地附件：@"C:\\doc\\nul"\n\n本地附件：@"/tmp/raw"'),
  ).toBe(true)
  const replay = parseMessage({ role: 'user', content: message })!
  expect(replay.original).toBe('inspect')
  expect(replay.text).not.toContain('xxxxx')
})

test('C09 disabled manual compaction never completes /compact as /auto-compact', async () => {
  const { type, key, submit } = setup()
  type('/')
  expect(screen.queryByText('/compact')).toBeNull()
  expect(screen.getByText('/auto-compact')).toBeTruthy()
  type('/compact')
  expect(screen.queryByRole('option')).toBeNull()
  await act(async () => { key('Enter') })
  expect(submit).toHaveBeenCalledWith({ text: '/compact', files: [] })
})

test('C06 command groups, prefix sort, columns, click, escape and complete command preference', async () => {
  const commands = ['skill', 'prompt', 'extension', 'custom'].map((source, i) => ({
    name: ['skill', 'prompt', 'xco', 'code'][i],
    source,
    description: source,
  }))
  const { props, update, type, key, el, submit } = setup({ commands })
  type('/')
  update({ settings: { ...props.settings, manualCompaction: true } })
  const options = screen.getAllByRole('option')
  expect(options.map((o) => o.dataset.tip).slice(-4)).toEqual(['custom', 'extension', 'prompt', 'skill'])
  expect(options).toHaveLength(12)
  Object.defineProperty(options[0].closest('.ch-suggestions'), 'clientWidth', { value: 720 })
  key('ArrowDown')
  key('ArrowLeft')
  expect(options[2].getAttribute('aria-selected')).toBe('true')
  key('Tab')
  expect(el.value).toBe('/compact ')
  type('/co')
  expect(screen.getAllByRole('option').map((o) => o.querySelector('span')?.textContent)).toEqual([
    '/compact',
    '/copy',
    '/auto-compact',
    '/code',
    '/xco',
  ])
  fireEvent.click(screen.getByRole('option', { name: /^\/code\s*custom$/ }))
  expect(el.value).toBe('/code ')
  type('/')
  key('Escape')
  expect(screen.queryByRole('option')).toBeNull()
  type('/copy')
  await act(async () => {
    key('Enter')
  })
  expect(submit).toHaveBeenCalledWith({ text: '/copy', files: [] })
  update({ settings: { ...props.settings, ctrlEnter: true } })
  type('/copy')
  key('Enter')
  expect(el.value).toBe('/copy ')
  await act(async () => {
    key('Enter', { ctrlKey: true })
  })
  expect(submit).toHaveBeenCalledTimes(2)
})

test('jump to latest keeps following when content grows before the pending scroll event', () => {
  vi.useFakeTimers()
  native.invoke.mockResolvedValue(undefined)
  native.listen.mockResolvedValue(() => {})
  let resize!: () => void
  vi.stubGlobal('ResizeObserver', class {
    constructor(callback: () => void) { resize = callback }
    observe() {}
    disconnect() {}
  })
  const { container } = render(
    <Chat
      session={{ id: crypto.randomUUID(), title: '', root: '', created: 1, updated: 1 }}
      active
      settings={{ size: 14, width: 600, face: '', mono: '', theme: '', language: '', tools: [], webTools: [] }}
      onTitle={vi.fn()} onBusy={vi.fn()} onSettings={vi.fn()} onOpenFile={vi.fn()}
    />,
  )
  const el = container.querySelector<HTMLDivElement>('.ch-scroll')!
  const jump = () => screen.queryByRole('button', { name: '回到最新消息' })
  let height = 900, viewport = 400, top = 0
  Object.defineProperties(el, {
    scrollHeight: { get: () => height },
    clientHeight: { get: () => viewport },
    scrollTop: { get: () => top, set: (y: number) => { top = Math.min(y, height - viewport) } },
  })
  act(resize)
  expect(top).toBe(500)
  el.scrollTop = 300
  fireEvent.scroll(el)
  height += 100
  act(resize)
  expect(top).toBe(300)
  fireEvent.click(jump()!)
  expect(top).toBe(600)

  // Replacing a stream with a tool result can briefly shrink the transcript and
  // clamp scrollTop before the next result arrives, all before ResizeObserver.
  for (const [shrink, growth, composerGrowth] of [[0, 100, 0], [75, 155, 0], [0.5, 90, 0], [40, 40, 60]]) {
    height -= shrink
    el.scrollTop = height - viewport
    height += growth
    viewport -= composerGrowth
    fireEvent.scroll(el)
    act(resize)
    expect(top).toBe(height - viewport)
    expect(jump()).toBeNull()
  }
  // A real upward gesture still wins if another response arrives in the same frame.
  const reading = top - 150
  fireEvent.wheel(el, { deltaY: -150 })
  height += 80
  el.scrollTop = reading
  fireEvent.scroll(el)
  height += 100
  act(resize)
  expect(top).toBe(reading)
  expect(jump()).toBeTruthy()
  el.scrollTop = height - viewport
  fireEvent.scroll(el)
  height += 100
  act(resize)
  expect(top).toBe(height - viewport)
  expect(jump()).toBeNull()
})

test('loop icons accompany live status text only, keeping errors, streams and paused queues still', async () => {
  vi.useFakeTimers()
  native.invoke.mockResolvedValue(undefined)
  native.listen.mockResolvedValue(() => {})
  vi.stubGlobal('ResizeObserver', class { observe() {} disconnect() {} })
  const session = { id: crypto.randomUUID(), title: '', root: '', created: 1, updated: 1 }
  const slot = draftFor(session, false, true)
  slot.update({}, [{ text: 'next', files: [] }])
  const { container } = render(
    <Chat
      session={session}
      active
      settings={{ size: 14, width: 600, face: '', mono: '', theme: '', language: '', tools: [], webTools: [] }}
      onTitle={vi.fn()} onBusy={vi.fn()} onSettings={vi.fn()} onOpenFile={vi.fn()}
    />,
  )
  const emit = (payload: unknown) => act(() => { native.listen.mock.calls[0][1]({ payload }) })
  const icon = () => container.querySelector('.ch-status .ch-pixels')
  const queued = () => container.querySelector('.ch-queue [data-activity="queued"]')
  await act(() => vi.advanceTimersByTimeAsync(0))
  expect(icon()?.getAttribute('data-activity')).toBe('connecting')
  expect(queued()).toBeNull()
  emit({ type: 'agent_start' })
  expect(queued()).toBeTruthy()
  emit({ type: 'message_update', assistantMessageEvent: { type: 'thinking_start' } })
  expect(screen.getByRole('status').textContent).toBe('思考中')
  expect(icon()?.getAttribute('aria-hidden')).toBe('true')
  expect(icon()?.getAttribute('data-activity')).toBe('thinking')
  emit({ type: 'message_update', assistantMessageEvent: { type: 'text_delta', delta: 'answer' } })
  expect(icon()).toBeNull()
  emit({ type: 'compaction_start' })
  expect(icon()?.getAttribute('data-activity')).toBe('compacting')
  emit({ type: 'compaction_end', reason: 'auto', result: {} })
  expect(icon()).toBeNull()
  emit({ type: 'tool_execution_start', toolName: 'bash', toolCallId: 'tool', args: { command: 'echo QA' } })
  expect(icon()?.getAttribute('data-activity')).toBe('tool')
  expect(container.querySelector('.ch-progress')?.textContent).toContain('echo QA')
  emit({ type: 'tool_execution_end', toolCallId: 'tool' })
  expect(icon()?.getAttribute('data-activity')).toBe('waiting')
  emit({ type: 'extension_ui_request', method: 'notify', notifyType: 'error', message: 'fail' })
  expect(icon()).toBeNull()
  expect(screen.getByRole('status').textContent).toBe('fail')
  emit({ type: 'agent_settled', aborted: true })
  expect(queued()).toBeNull()
  expect(screen.getByText('已暂停 · 1')).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: '移除' }))
  expect(slot.queue).toEqual([])
})

test('C02 selection menu disabled/enabled, copy and quote into the active chat', async () => {
  vi.useFakeTimers()
  native.invoke.mockResolvedValue(undefined)
  native.listen.mockResolvedValue(() => {})
  vi.stubGlobal(
    'ResizeObserver',
    class {
      observe() {}
      disconnect() {}
    },
  )
  const writeText = vi.fn()
  vi.stubGlobal('navigator', { clipboard: { writeText } })
  const props = {
    session: { id: crypto.randomUUID(), title: '', root: '', created: 1, updated: 1 },
    active: true,
    settings: { size: 14, width: 600, face: '', mono: '', theme: '', language: '', tools: [], webTools: [] },
    onTitle: vi.fn(),
    onBusy: vi.fn(),
    onSettings: vi.fn(),
    onOpenFile: vi.fn(),
  }
  const ui = render(<Chat {...props} />)
  const messages = ui.container.querySelector('.ch-messages')!
  const selected = document.createTextNode('  one\ntwo  ')
  messages.append(selected)
  const selectText = () => {
    const range = document.createRange()
    range.selectNodeContents(selected)
    window.getSelection()!.removeAllRanges()
    window.getSelection()!.addRange(range)
    fireEvent.mouseUp(messages)
  }
  selectText()
  expect(ui.container.querySelector('.ch-selection')).toBeNull()
  ui.rerender(<Chat {...props} settings={{ ...props.settings, selectionMenu: true }} />)
  const input = ui.container.querySelector('textarea')!
  fireEvent.change(input, { target: { value: 'ab' } })
  input.setSelectionRange(1, 1)
  selectText()
  const [copy, quote] = ui.container.querySelectorAll('.ch-selection button')
  await act(async () => {
    fireEvent.click(copy)
  })
  expect(writeText).toHaveBeenCalledWith('one\ntwo')
  fireEvent.click(quote)
  expect(input.value).toBe('a> one\n> two\n\nb')
})
