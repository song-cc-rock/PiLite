// @vitest-environment jsdom
import { afterEach, expect, test, vi } from 'vitest'
import { act, renderHook } from '@testing-library/react'
import { useSyncExternalStore } from 'react'
import { spawn } from 'node:child_process'
import { createInterface } from 'node:readline'
import { existsSync, mkdtempSync, rmSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { tmpdir } from 'node:os'
import { createServer } from 'node:http'
import { once } from 'node:events'
import { rpc, subscribe } from '../ui/rpc'
import { ChatRuntime, type Model, type Props } from '../ui/chatRuntime'

const bridge = vi.hoisted(() => ({ listen: vi.fn(), invoke: vi.fn() }))
vi.mock('@tauri-apps/api/event', () => ({ listen: bridge.listen }))
vi.mock('@tauri-apps/api/core', async (original) => ({
  ...(await original<object>()),
  invoke: bridge.invoke,
}))
const model = { provider: 'pilite', id: 'mock', name: 'Mock' }
const draft = (text: string) => ({ text, files: [] })
const ready = {
  type: 'extension_ui_request',
  method: 'setStatus',
  statusKey: 'pilite-approval',
  statusText: 'ready',
}
const confirm = { type: 'extension_ui_request', method: 'confirm', id: 'approval' }
const delta = (delta: string) => ({
  type: 'message_update',
  assistantMessageEvent: { type: 'text_delta', delta },
})
let unmount: (() => void) | undefined
function setup(
  options: {
    id?: string
    settings?: Partial<Props['settings']>
    models?: Model[]
    thinkingLevel?: string
    history?: boolean
    missing?: boolean
    streaming?: boolean
    write?: (command: any) => void
    answer?: string
    textOnly?: boolean
    hold?: string
    mode?: string
  } = {},
) {
  const props: Props = {
    session: { id: options.id || crypto.randomUUID(), root: '', title: '', created: 1, updated: 1 },
    active: true,
    settings: {
      theme: '',
      language: '',
      face: '',
      mono: '',
      size: 14,
      width: 600,
      tools: ['write'],
      webTools: [],
      approval: 'ask',
      queueWhileBusy: true,
      ...options.settings,
    },
    onTitle: vi.fn(),
    onBusy: vi.fn(),
    onComplete: vi.fn(),
    onSettings: vi.fn(),
    onOpenFile: vi.fn(),
  }
  const chat = new ChatRuntime(props)
  let emit: (payload: any) => void = () => {
    throw Error('listener not installed')
  }
  const writes: any[] = []
  let current = model, thinkingLevel = options.thinkingLevel
  bridge.listen.mockImplementation(async (channel, callback) => {
    expect(channel).toBe(`pi:${props.session.id}`)
    emit = (payload) => callback({ payload })
    return vi.fn()
  })
  const reply = ({ id, type: command }: any, data?: any) =>
    emit({ type: 'response', command, id, success: true, data })
  bridge.invoke.mockImplementation(async (name, { command, settings }) => {
    if (name === 'agent_stop') return
    expect(name).toBe('agent_rpc')
    expect(settings.approval).toBe('ask')
    writes.push(command)
    if (options.write) return options.write(command)
    if (command.type === options.hold) return
    switch (command.type) {
      case 'get_state':
        if (!options.missing) emit(ready)
        return reply(command, {
          model: current,
          thinkingLevel,
          isStreaming: options.streaming,
          steeringMode: options.mode || 'one-at-a-time',
          followUpMode: options.mode || 'one-at-a-time',
        })
      case 'get_entries':
        return reply(command, options.history
          ? { entries: [{ id: '1', message: { role: 'user', content: 'previous' } }], leafId: '1' }
          : { entries: [], leafId: null })
      case 'get_available_models':
        return reply(command, { models: options.models || [options.textOnly ? { ...model, input: ['text'] } : model] })
      case 'get_last_assistant_text':
        return reply(command, { text: options.answer })
      case 'get_commands':
        return reply(command, { commands: [{ source: 'skill', name: 'test', description: '' }] })
      case 'get_session_stats':
      case 'set_session_name':
        return reply(command, {})
      case 'prompt':
        return reply(command, { disposition: 'started' })
      case 'set_model':
        current = { ...model, provider: command.provider, id: command.modelId }
        return reply(command)
      case 'set_thinking_level':
        thinkingLevel = command.level
        return reply(command)
      case 'set_steering_mode':
      case 'set_follow_up_mode':
      case 'clear_queue':
        return reply(command)
      case 'abort':
      case 'extension_ui_response':
        return
      default:
        throw Error(command.type)
    }
  })
  unmount = chat.mount()
  return { chat, props, emit, writes, reply }
}
afterEach(() => {
  unmount?.()
  unmount = undefined
  vi.useRealTimers()
  vi.clearAllMocks()
  localStorage.clear()
})

const other = { provider: 'other', id: 'mock', name: 'Other', reasoning: true, thinkingLevelMap: { max: 'max' } }
async function openChat(options: Parameters<typeof setup>[0] = {}) {
  unmount?.()
  const next = setup({ models: [model, other], thinkingLevel: 'medium', ...options })
  await vi.advanceTimersByTimeAsync(0)
  return next
}

test('G05 new tasks inherit the last selection even before sending; the first prompt uses both settings', async () => {
  vi.useFakeTimers()
  const first = await openChat()
  first.chat.choose(other)
  first.chat.effort('max')

  const next = await openChat()
  expect(next.chat.view).toMatchObject({ model: 'other/mock', effort: 'max' })
  await next.chat.submit(draft('start'))
  expect(next.writes.filter(c => ['set_model', 'set_thinking_level', 'prompt'].includes(c.type))).toMatchObject([
    { type: 'set_model', provider: 'other', modelId: 'mock' },
    { type: 'set_thinking_level', level: 'max' },
    { type: 'prompt' },
  ])
  next.emit({ type: 'agent_settled', aborted: false })
  next.chat.resetEffort()
  expect(next.chat.view.effort).toBe('medium')

  const reset = await openChat()
  expect(reset.chat.view).toMatchObject({ model: 'other/mock', effort: 'medium' })
})

test('G05 changing only effort remembers the model; saved sessions and Pi history override new task defaults', async () => {
  vi.useFakeTimers()
  const original = await openChat()
  original.chat.effort('low')

  const another = await openChat({ settings: { defaultProvider: 'other' } })
  expect(another.chat.view).toMatchObject({ model: 'pilite/mock', effort: 'low' })
  another.chat.choose(other)
  another.chat.effort('high')

  const reopened = await openChat({ id: original.props.session.id })
  expect(reopened.chat.view).toMatchObject({ model: 'pilite/mock', effort: 'low' })
  const history = await openChat({ history: true })
  expect(history.chat.view).toMatchObject({ model: 'pilite/mock', effort: 'medium' })
  const fresh = await openChat()
  expect(fresh.chat.view).toMatchObject({ model: 'other/mock', effort: 'high' })
})

test('G05 sending updates defaults, but a later background level change stays local to that session', async () => {
  vi.useFakeTimers()
  const first = await openChat()
  first.chat.choose(other)
  const history = await openChat({ history: true })
  await history.chat.submit(draft('continue'))
  history.props.active = false
  history.emit({ type: 'thinking_level_changed', level: 'high' })

  const fresh = await openChat()
  expect(fresh.chat.view).toMatchObject({ model: 'pilite/mock', effort: 'medium' })
  const reopened = await openChat({ id: history.props.session.id })
  expect(reopened.chat.view).toMatchObject({ model: 'pilite/mock', effort: 'high' })
})

test('G05 effort is scoped to provider/model and invalid levels or disabled defaults are skipped', async () => {
  vi.useFakeTimers()
  const { chat } = await openChat()
  chat.effort('off')
  chat.choose(other)
  chat.effort('max')
  chat.choose(model)
  expect(chat.view.effort).toBe('off')
  chat.choose(other)
  expect(chat.view.effort).toBe('max')

  const changed = await openChat({ models: [model, { ...other, thinkingLevelMap: {} }] })
  expect(changed.chat.view.effort).not.toBe('max')
  await changed.chat.submit(draft('start'))
  expect(changed.writes.some(c => c.type === 'set_thinking_level')).toBe(false)

  const disabled = await openChat({ settings: { disabled: ['other/mock'] } })
  expect(disabled.chat.view).toMatchObject({ model: 'pilite/mock', effort: 'off' })
})

test('C04/C05 text-only models reject images before prompt; file payload and bubble keep distinct representations', async () => {
  const { chat, writes } = setup({ textOnly: true })
  const picture = { type: 'image' as const, mimeType: 'image/png', data: 'AA==' }
  await expect(chat.submit({ text: '', files: [{ label: 'p', picture, size: 1 }] })).rejects.toThrow()
  expect(writes.some((c) => c.type === 'prompt')).toBe(false)
  const prompt = '<file source="PiLite" name="f">\nsecret &amp; file\n</file>'
  await chat.submit({ text: 'inspect', files: [{ label: 'f', prompt, size: 13 }] })
  expect(writes.at(-1)).toMatchObject({ type: 'prompt', message: 'inspect\n\n' + prompt, images: [] })
  expect(chat.view.messages[0].original).toBe('inspect')
  expect(chat.view.messages[0].text).not.toContain('secret')
})

test('C08 a side chat rejects nested /side before opening another session', async () => {
  const { chat, props, writes } = setup()
  props.session.isSide = true
  const clone = vi.fn()
  window.addEventListener('pilite:clone', clone)
  try {
    await expect(chat.submit(draft('/side nested'))).rejects.toThrow('侧聊中不能再创建侧聊。')
    expect(clone).not.toHaveBeenCalled()
    expect(writes.some((c) => c.type === 'prompt')).toBe(false)
  } finally {
    window.removeEventListener('pilite:clone', clone)
  }
})

test('C06/C07 builtins reject attachments and references; busy only accepts session and copy', async () => {
  const { chat, writes } = setup({ answer: 'reply' })
  for (const reference of [undefined, 'id']) {
    await expect(
      chat.submit({ text: '/copy', files: [{ reference, label: 'doc', size: 1 }] }),
    ).rejects.toThrow()
  }
  await chat.submit(draft('start'))
  for (const name of ['auto-compact', 'clone', 'compact', 'name', 'reload', 'side']) {
    await expect(chat.submit(draft('/' + name))).rejects.toThrow()
  }
  await chat.submit(draft('/session'))
  expect(writes.at(-1).type).toBe('get_session_stats')
  const writeText = vi.fn().mockResolvedValueOnce(undefined).mockRejectedValueOnce(Error('clipboard busy'))
  vi.stubGlobal('navigator', { clipboard: { writeText } })
  try {
    await chat.submit(draft('/copy'))
    expect(writeText).toHaveBeenCalledWith('reply')
    await expect(chat.submit(draft('/copy'))).rejects.toThrow('clipboard busy')
  } finally {
    vi.unstubAllGlobals()
  }
  expect(writes.filter((c) => c.type === 'prompt')).toHaveLength(1)
})

test('C07 empty copy, name argument and dialog cancellation/confirmation, reload invalidates command cache', async () => {
  const { chat, props, writes } = setup()
  await expect(chat.submit(draft('/copy'))).rejects.toThrow()
  await chat.submit(draft('/name'))
  expect(chat.view.menu).toBe('name')
  chat.menu()
  expect(props.onTitle).not.toHaveBeenCalled()
  await chat.submit(draft('/name  new\r\nname  '))
  expect(writes.at(-1)).toMatchObject({ type: 'set_session_name', name: 'new name' })
  expect(props.onTitle).toHaveBeenCalledWith('new name')
  await chat.submit(draft('/name'))
  await chat.rename(' dialog ')
  expect(chat.view.menu).toBe('')
  expect(props.onTitle).toHaveBeenLastCalledWith('dialog')
  await chat.loadCommands()
  await chat.loadCommands()
  expect(chat.view.commands).toHaveLength(1)
  await chat.submit(draft('/reload'))
  expect(chat.view.commands).toEqual([])
  await chat.loadCommands()
  expect(writes.filter((c) => c.type === 'get_commands')).toHaveLength(2)
  expect(writes.filter((c) => c.type === 'get_state')).toHaveLength(2)
})

test('unmount during listener registration cannot forward stale approvals after remount', async () => {
  let release!: () => void
  bridge.listen.mockImplementationOnce(
    () =>
      new Promise((resolve) => {
        release = () => resolve(vi.fn())
      }),
  )
  const { props } = setup()
  const old = rpc(
    props.session,
    { type: 'extension_ui_response', id: 'old', confirmed: true },
    props.settings,
  )
  unmount!()
  unmount = subscribe(props.session.id, vi.fn())
  release()
  await expect(old).rejects.toThrow('disconnected')
  expect(bridge.invoke.mock.calls.some(([name]) => name === 'agent_rpc')).toBe(false)
})

test('快速重开会话时等待旧进程退出，再监听同一会话并恢复历史', async () => {
  vi.useFakeTimers()
  const { props, writes, emit } = setup()
  let finish!: () => void
  bridge.invoke.mockImplementationOnce(() => new Promise<void>((resolve) => { finish = resolve }))
  unmount!()
  const reopened = new ChatRuntime(props)
  unmount = reopened.mount()
  await vi.advanceTimersByTimeAsync(0)
  const listening = bridge.listen.mock.calls.length
  emit({ type: 'process_exit' })
  finish()
  await vi.advanceTimersByTimeAsync(0)
  expect(listening).toBe(1)
  expect(writes.map(({ type }) => type)).toContain('get_entries')
  expect(reopened.view.error).toBe(false)
})

test('no approval status: fail closed before prompt', async () => {
  const { chat, writes } = setup({ missing: true })
  await expect(chat.submit(draft('blocked'))).rejects.toThrow()
  expect(writes.map((c) => c.type)).toEqual(['get_state'])
  expect(chat.view.busy).toBe(false)
})

test('后台流式文本保留最新快照，审批仍立即通知，切回后继续刷新', async () => {
  vi.useFakeTimers()
  const { chat, props, emit } = setup()
  await chat.submit(draft('first'))
  emit({ type: 'agent_start' })
  props.active = false
  const view = renderHook(() => useSyncExternalStore(chat.listen, chat.snapshot))
  await act(async () => {
    emit(delta('a'))
    emit(delta('b'))
    await vi.advanceTimersByTimeAsync(60)
  })
  expect(view.result.current.stream).toBe('')
  props.active = true
  view.rerender()
  expect(view.result.current.stream).toBe('ab')
  await act(async () => {
    emit(delta('c'))
    await vi.advanceTimersByTimeAsync(60)
  })
  expect(view.result.current.stream).toBe('abc')
  props.active = false
  act(() => emit(confirm))
  expect(view.result.current.requests).toEqual([confirm])
  view.unmount()
})

test('loop activity follows events, not localized text, and clears on streaming, errors and settlement', async () => {
  const { chat, emit, props } = setup()
  await chat.submit(draft('first'))
  expect(chat.view.activity).toBe('working')
  const think = () => emit({ type: 'message_update', assistantMessageEvent: { type: 'thinking_start' } })
  think()
  expect(chat.view).toMatchObject({ activity: 'thinking', status: '思考中' })
  emit({ type: 'extension_ui_request', method: 'notify', message: '思考中' })
  expect(chat.view.activity).toBeUndefined()
  emit({ type: 'auto_retry_start', attempt: 2, maxAttempts: 3 })
  expect(chat.view).toMatchObject({ activity: 'retrying', status: '正在重试 2/3' })
  emit({ type: 'compaction_start' })
  expect(chat.view.activity).toBe('compacting')
  expect(chat.view.compacting).toBe(false) // Auto compaction must not change manual control flow.
  emit({ type: 'compaction_end', reason: 'auto', result: {} })
  expect(chat.view.activity).toBeUndefined()
  props.settings.queueWhileBusy = false
  await chat.submit(draft('steer'))
  expect(chat.view.activity).toBe('steering')
  emit({ type: 'queue_update', steering: ['steer'] })
  expect(chat.view).toMatchObject({ activity: 'queued', status: '排队中 · 1' })
  emit({ type: 'queue_update', steering: [] })
  expect(chat.view.activity).toBe('working')
  think()
  emit(delta('a'))
  expect(chat.view.activity).toBeUndefined()
  think()
  emit(delta('b'))
  expect(chat.view).toMatchObject({ stream: 'ab', status: '', activity: undefined })
  think()
  emit({ type: 'agent_settled', aborted: false })
  expect(chat.view).toMatchObject({ busy: false, activity: undefined })
  think()
  expect(chat.view.activity).toBeUndefined()
  await chat.submit(draft('next'))
  emit({ type: 'process_error', message: 'offline' })
  expect(chat.view).toMatchObject({ busy: false, activity: undefined, status: 'offline', error: true })
})

test('manual compression shows progress only while pending and preserves the final notice', async () => {
  vi.useFakeTimers()
  const { chat, props, writes, reply, emit } = setup({ hold: 'compact' })
  props.settings.manualCompaction = true
  await chat.submit(draft('first'))
  emit({ type: 'agent_settled', aborted: false })
  const task = chat.compact()
  await vi.advanceTimersByTimeAsync(0)
  expect(chat.view).toMatchObject({ activity: 'compacting', busy: true, compacting: true })
  reply(writes.at(-1), { tokensBefore: 200, estimatedTokensAfter: 80 })
  await task
  expect(chat.view).toMatchObject({ busy: false, compacting: false, activity: undefined, notice: { error: false } })
  expect(chat.view.notice?.text).toContain('200 → 约 80 tokens')
})

test('background streaming: authoritative final text, retry boundary and one continuous busy interval', async () => {
  vi.useFakeTimers()
  const { chat, props, emit, writes } = setup()
  await chat.submit(draft('first'))
  emit({ type: 'agent_start' })
  props.active = false
  await chat.submit(draft('second'))
  emit(delta('a'))
  emit(delta('b'))
  await vi.advanceTimersByTimeAsync(60)
  expect(chat.view.stream).toBe('ab')
  emit(delta('c'))
  emit({ type: 'message_end', message: { role: 'assistant', content: [{ type: 'text', text: 'abc!' }] } })
  emit({ type: 'agent_end' })
  await vi.advanceTimersByTimeAsync(100)
  expect(chat.view.stream).toBe('')
  expect(chat.view.messages.map((m) => m.text)).toEqual(['first', 'abc!'])
  expect(chat.view.queue).toHaveLength(1)
  emit({ type: 'agent_settled', aborted: false })
  await vi.advanceTimersByTimeAsync(0)
  expect(writes.filter((c) => c.type === 'prompt').map((c) => c.message)).toEqual(['first', 'second'])
  emit({ type: 'agent_start' })
  emit(delta('unfinished'))
  emit({ type: 'process_error', message: 'disconnected' })
  expect(chat.view.messages.at(-1)?.text).toBe('unfinished')
  expect(props.onBusy).toHaveBeenCalledTimes(2)
  expect(props.onBusy).toHaveBeenLastCalledWith(false)
})

test('reattach busy; expire background dialogs and deny pending approvals during stop until abort returns', async () => {
  vi.useFakeTimers()
  const { chat, props, emit, writes, reply } = setup({ streaming: true })
  props.active = false
  const pending = vi.fn()
  window.addEventListener('pilite:pending', pending)
  try {
    await vi.advanceTimersByTimeAsync(0)
    expect(chat.view.busy).toBe(true)
    emit({ ...confirm, id: 'expired', timeout: 20 })
    await vi.advanceTimersByTimeAsync(20)
    expect(chat.view.requests).toEqual([])
    await chat.respond('expired', { confirmed: true })
    expect(writes.some((c) => c.type === 'extension_ui_response')).toBe(false)
    emit(confirm)
    const stopped = chat.interrupt()
    await vi.advanceTimersByTimeAsync(0)
    emit({ ...confirm, id: 'late' })
    emit({ type: 'agent_settled', aborted: true })
    await vi.advanceTimersByTimeAsync(0)
    emit({ type: 'tool_execution_end', toolCallId: 'late' })
    emit({ type: 'queue_update', steering: ['late'] })
    expect(chat.view).toMatchObject({ stopping: true, activity: 'stopping' })
    expect(writes.slice(-4).map((c) => c.type)).toEqual([
      'clear_queue',
      'abort',
      'extension_ui_response',
      'extension_ui_response',
    ])
    expect(writes.slice(-2).map((c) => [c.id, c.cancelled])).toEqual([
      ['approval', true],
      ['late', true],
    ])
    reply(writes.find((c) => c.type === 'abort'))
    await stopped
    expect(chat.view.busy).toBe(false)
    expect(pending.mock.calls.map(([event]) => event.detail.count)).toEqual([1, 0, 1, 0])
  } finally {
    window.removeEventListener('pilite:pending', pending)
  }
})

test('D06 steer bypasses the local queue; background image drafts advance once per successful settlement', async () => {
  vi.useFakeTimers()
  const { chat, props, writes, emit } = setup()
  const prompts = () => writes.filter((c) => c.type === 'prompt')
  await chat.submit(draft('first'))
  emit({ type: 'agent_start' })
  props.settings.queueWhileBusy = false
  await chat.submit(draft('extra'))
  expect(prompts().at(-1)).toMatchObject({ message: 'extra', streamingBehavior: 'steer' })
  props.settings.queueWhileBusy = true
  const picture = { type: 'image' as const, mimeType: 'image/png', data: 'AA==' }
  const items = ['A', 'B', 'C'].map((text) => ({ text, files: [{ label: 'p', picture, size: 1 }] }))
  for (const item of items) await chat.submit(item)
  chat.remove(items[1])
  props.active = false
  emit({ type: 'message_end', message: { role: 'assistant', content: 'answer' } })
  emit({ type: 'agent_end' })
  await vi.advanceTimersByTimeAsync(0)
  expect(prompts()).toHaveLength(2)
  for (const message of ['A', 'C']) {
    emit({ type: 'agent_settled', aborted: false })
    await vi.advanceTimersByTimeAsync(0)
    expect(prompts().at(-1)).toMatchObject({ message, images: [picture], streamingBehavior: 'followUp' })
    emit({ type: 'agent_start' })
    emit({ type: 'message_end', message: { role: 'user', content: message } })
    props.active = true
  }
  emit({ type: 'agent_settled', aborted: false })
  expect(prompts().map((c) => c.message)).toEqual(['first', 'extra', 'A', 'C'])
  expect(chat.view.messages.map((m) => m.text)).toEqual(['first', 'extra', 'answer', 'A', 'C'])
  expect(vi.mocked(props.onBusy).mock.calls).toEqual([[true], [false]])
  expect(props.onComplete).toHaveBeenCalledTimes(1)
})

test('H02 abort, provider failure, exit and stale settlements never report success', async () => {
  const { chat, props, emit } = setup()
  await chat.submit(draft('aborted'))
  emit({ type: 'agent_settled', aborted: true })
  emit({ type: 'agent_settled', aborted: false })
  await chat.submit(draft('failed'))
  emit({ type: 'agent_start' })
  emit({ type: 'message_end', message: { role: 'assistant', stopReason: 'error', errorMessage: 'failed' } })
  emit({ type: 'agent_settled', aborted: false })
  await chat.submit(draft('disconnected'))
  emit({ type: 'process_exit' })
  expect(props.onComplete).not.toHaveBeenCalled()
})

test('D05/D07 reconnect discovers streaming before resume or submit; failure keeps drafts paused', async () => {
  vi.useFakeTimers()
  const options = { streaming: false }
  const { chat, emit, writes } = setup(options)
  await chat.submit(draft('start'))
  await chat.submit(draft('next'))
  emit({ type: 'process_exit' })
  options.streaming = true
  await chat.resume()
  expect(chat.view.busy).toBe(true)
  expect(chat.view.queue).toEqual([draft('next')])
  emit({ type: 'process_exit' })
  await chat.submit(draft('after reconnect'))
  expect(chat.view.queue).toEqual([draft('next'), draft('after reconnect')])
  emit({ type: 'message_end', message: { role: 'assistant', stopReason: 'error', errorMessage: 'failed' } })
  emit({ type: 'agent_settled', aborted: false })
  await vi.advanceTimersByTimeAsync(0)
  expect(chat.view).toMatchObject({ busy: false, error: true })
  expect(writes.filter((c) => c.type === 'prompt')).toHaveLength(1)
  // Another live run can be reattached without agent_start; the old failure must not leak.
  emit({ type: 'process_exit' })
  await chat.resume()
  emit({ type: 'agent_settled', aborted: false })
  await vi.advanceTimersByTimeAsync(0)
  expect(writes.at(-1).message).toBe('next')
  expect(chat.view.queue).toEqual([draft('after reconnect')])
})

test('D07 unavailable model and failed prompt restore only the queue head for manual retry', async () => {
  vi.useFakeTimers()
  const options = { hold: '' }
  const { chat, emit, writes } = setup(options)
  await chat.submit(draft('first'))
  await chat.submit(draft('second'))
  await chat.submit(draft('third'))
  chat.update({ models: [] })
  emit({ type: 'agent_settled', aborted: false })
  await vi.advanceTimersByTimeAsync(0)
  expect(chat.view).toMatchObject({ busy: false, error: true, queue: [draft('second'), draft('third')] })
  chat.update({ models: [model] })
  options.hold = 'prompt'
  const retry = chat.resume()
  await vi.advanceTimersByTimeAsync(0)
  emit({ type: 'response', id: writes.at(-1).id, success: false, error: 'offline' })
  await retry
  expect(chat.view.queue).toEqual([draft('second'), draft('third')])
  expect(chat.view.messages.map((m) => m.text)).toEqual(['first'])
  options.hold = ''
  await chat.resume()
  expect(chat.view.messages.map((m) => m.text)).toEqual(['first', 'second'])
})

test('D07 repeated stop during queued model selection releases draft before a late RPC reply', async () => {
  vi.useFakeTimers()
  const options = { hold: 'set_model' }
  const { chat, emit, writes, reply } = setup(options)
  await chat.submit(draft('first'))
  await chat.submit(draft('second'))
  await chat.submit(draft('third'))
  chat.update({ model: 'pilite/other', models: [model, { ...model, id: 'other' }] })
  emit({ type: 'agent_settled', aborted: false })
  await vi.advanceTimersByTimeAsync(0)
  const selection = writes.at(-1)
  expect(selection.type).toBe('set_model')
  const stop = chat.interrupt()
  await chat.interrupt()
  await vi.advanceTimersByTimeAsync(0)
  expect(writes.slice(-2).map((c) => c.type)).toEqual(['clear_queue', 'abort'])
  reply(writes.at(-1))
  await stop
  emit({ type: 'agent_settled', aborted: false })
  await vi.advanceTimersByTimeAsync(0)
  expect(chat.view).toMatchObject({ busy: false, stopping: false, queue: [draft('second'), draft('third')] })
  options.hold = ''
  chat.choose(model)
  await chat.resume()
  reply(selection)
  await vi.advanceTimersByTimeAsync(0)
  expect(chat.view.busy).toBe(true)
  expect(writes.filter((c) => c.type === 'prompt').map((c) => c.message)).toEqual(['first', 'second'])
})

test('D07 late prompt acknowledgement cannot resurrect the stop button', async () => {
  vi.useFakeTimers()
  const { chat, writes, reply } = setup({ hold: 'prompt' })
  const sending = chat.submit(draft('first'))
  await vi.advanceTimersByTimeAsync(0)
  const prompt = writes.at(-1)
  const stop = chat.interrupt()
  await vi.advanceTimersByTimeAsync(0)
  reply(writes.at(-1))
  await stop
  reply(prompt, { disposition: 'started' })
  await sending
  expect(chat.view.busy).toBe(false)
})

test.each([true, false])('D08 sync both queue modes (all=%s), stop one Agent without aborting bash', async (all) => {
  const { chat, props, emit, writes } = setup({ mode: all ? 'one-at-a-time' : 'all' })
  props.settings.steerAll = props.settings.followAll = all
  await chat.submit(draft('first'))
  const mode = all ? 'all' : 'one-at-a-time'
  expect(writes.slice(-3, -1)).toMatchObject([
    { type: 'set_steering_mode', mode },
    { type: 'set_follow_up_mode', mode },
  ])
  props.active = false
  emit({ type: 'tool_execution_start', toolCallId: 'a', toolName: 'Agent', args: { agent: 'x', task: 'y' } })
  emit({ type: 'tool_execution_start', toolCallId: 'b', toolName: 'bash', args: { command: 'echo hi' } })
  expect(chat.view.tools).toMatchObject([{ input: 'x · y' }, { input: 'echo hi', start: expect.any(Number) }])
  await chat.respond('pilite-stop:a', {})
  expect(writes.at(-1)).toEqual({ type: 'extension_ui_response', id: 'pilite-stop:a' })
  emit({ type: 'tool_execution_end', toolCallId: 'a' })
  expect(chat.view.tools.map((tool) => tool.id)).toEqual(['b'])
  emit({ type: 'tool_execution_end', toolCallId: 'b' })
  expect(chat.view).toMatchObject({ busy: true, tools: [], status: '等待模型响应', activity: 'waiting' })
  expect(writes.some((c) => c.type === 'abort')).toBe(false)
})

// Opt in after installing agent/ dependencies. No user config, external providers or real tool execution.
test.runIf(process.env.PILITE_CHAT_CHILD === '1')(
  'isolated Node Pi child with loopback SSE and a denied write',
  async () => {
    const cwd = mkdtempSync(join(tmpdir(), 'pilite-chat-'))
    let calls = 0
    let firstRequest = ''
    const server = createServer((req, res) => {
      if (!calls)
        req.setEncoding('utf8').on('data', (chunk) => {
          firstRequest += chunk
        })
      else req.resume()
      res.writeHead(200, { 'Content-Type': 'text/event-stream' })
      const chunk = (delta: any, finish_reason: string | null = null) =>
        res.write(
          `data: ${JSON.stringify({
            id: 'chatcmpl-qa',
            object: 'chat.completion.chunk',
            created: 1,
            model: 'mock',
            choices: [{ index: 0, delta, finish_reason }],
          })}\n\n`,
        )
      if (++calls !== 2) {
        chunk({
          role: 'assistant',
          tool_calls: [
            {
              index: 0,
              id: 'call_1',
              type: 'function',
              function: { name: 'write', arguments: JSON.stringify({ path: 'deny.txt', content: 'deny' }) },
            },
          ],
        })
        chunk({}, 'tool_calls')
      } else {
        chunk({ role: 'assistant', content: 'Hello' })
        chunk({ content: ' world' })
        chunk({}, 'stop')
      }
      res.end('data: [DONE]\n\n')
    })
    server.listen(0, '127.0.0.1')
    await once(server, 'listening')
    const address = server.address()
    if (!address || typeof address === 'string') throw Error('missing port')
    const runtime = process.env.PILITE_TEST_RUNTIME || resolve('agent')
    const node = process.env.PILITE_TEST_RUNTIME
      ? join(runtime, process.platform === 'win32' ? 'node.exe' : 'node')
      : process.execPath
    const pi = spawn(
      node,
      [join(runtime, 'session.mjs'), '--no-extensions', '--no-skills', '--tools', 'write'],
      {
        cwd,
        windowsHide: true,
        env: {
          SystemRoot: process.env.SystemRoot,
          HOME: cwd,
          USERPROFILE: cwd,
          TEMP: cwd,
          TMP: cwd,
          APPDATA: cwd,
          LOCALAPPDATA: cwd,
          PI_CODING_AGENT_DIR: join(cwd, 'agent'),
          PI_CODING_AGENT_SESSION_DIR: join(cwd, 'sessions'),
          PI_OFFLINE: '1',
          PILITE_APPROVAL: 'ask',
          PILITE_API_KEY_0: 'mock',
          PILITE_PROVIDER: JSON.stringify({
            api: 'openai-completions',
            baseUrl: `http://127.0.0.1:${address.port}/v1`,
            key: 'PILITE_API_KEY_0',
            models: ['mock'],
          }),
        },
      },
    )
    const closed = once(pi, 'close')
    const watchdog = setTimeout(() => pi.kill(), 35000)
    const { chat, emit } = setup({
      write: (c) => {
        pi.stdin.write(JSON.stringify(c) + '\n')
      },
    })
    chat.props.settings.steerAll = chat.props.settings.followAll = true
    const packets: string[] = []
    let modes: string[] = []
    createInterface({ input: pi.stdout }).on('line', (line) => {
      const event = JSON.parse(line)
      packets.push(event.type)
      if (event.id === 'inspect-modes') modes = [event.data.steeringMode, event.data.followUpMode]
      emit(event)
    })
    pi.stderr.pipe(process.stderr, { end: false })
    pi.on('exit', () => emit({ type: 'process_exit' }))
    try {
      const prompt = '<file source="PiLite" name="a.txt">\nC05 &amp; marker\n</file>'
      await chat.submit({ text: 'test', files: [{ label: 'a.txt', size: 12, prompt }] })
      await vi.waitFor(() => expect(chat.view.requests[0]?.method).toBe('confirm'), { timeout: 5000 })
      pi.stdin.write(JSON.stringify({ type: 'get_state', id: 'inspect-modes' }) + '\n')
      await vi.waitFor(() => expect(modes).toEqual(['all', 'all']))
      await chat.respond(chat.view.requests[0].id, { confirmed: false })
      await vi.waitFor(() => expect(chat.view.busy).toBe(false), { timeout: 5000 })
      expect(packets).toContain('message_update')
      expect(packets).toContain('agent_settled')
      expect(chat.view.messages.at(-1)?.text).toBe('Hello world')
      expect(calls).toBe(2)
      expect(JSON.stringify(JSON.parse(firstRequest).messages)).toContain(JSON.stringify('test\n\n' + prompt))
      expect(chat.view.messages[0].original).toBe('test')
      await chat.submit(draft('/name test\nchat'))
      expect(chat.props.onTitle).toHaveBeenCalledWith('test chat')
      await chat.submit(draft('stop during confirmation'))
      await vi.waitFor(() => expect(chat.view.requests[0]?.method).toBe('confirm'), { timeout: 5000 })
      await chat.submit(draft('remain paused'))
      await Promise.all([chat.interrupt(), chat.interrupt()])
      expect(chat.view.queue).toEqual([draft('remain paused')])
      expect(chat.view.busy).toBe(false)
      expect(chat.view.error).toBe(false)
      expect(chat.view.requests).toHaveLength(0)
      expect(calls).toBe(3)
      expect(existsSync(join(cwd, 'deny.txt'))).toBe(false)
    } finally {
      clearTimeout(watchdog)
      pi.kill()
      server.closeAllConnections()
      server.close()
      await closed
      rmSync(cwd, { recursive: true, force: true })
    }
  },
  45000,
)
