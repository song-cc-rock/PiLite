// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { act, cleanup, render, renderHook } from '@testing-library/react'
import { useSyncExternalStore } from 'react'
import Chat from '../ui/Chat'
import { ChatRuntime, type Props } from '../ui/chatRuntime'
import { rpc, stop, subscribe } from '../ui/rpc'

vi.mock('../ui/rpc', () => ({ rpc: vi.fn(), subscribe: vi.fn(), stop: vi.fn(async () => {}) }))
const model = { provider: 'qa', id: 'mock', name: 'Mock', reasoning: true }
let emit: (event: object) => void
function props(): Props {
  return {
    session: { id: crypto.randomUUID(), root: '', title: '', created: 1, updated: 1 },
    settings: {
      language: 'zh-CN', theme: '', face: '', mono: '', size: 14, width: 600, tools: [], webTools: [],
      providers: [{ id: 'qa' }], defaultModel: 'qa/mock',
    },
    welcome: <div>Welcome</div>, active: true,
    onTitle: vi.fn(), onBusy: vi.fn(), onSettings: vi.fn(), onOpenFile: vi.fn(),
  }
}
const types = () => vi.mocked(rpc).mock.calls.map(([, packet]) => packet.type)
beforeEach(() => {
  vi.useFakeTimers()
  vi.stubGlobal('ResizeObserver', class { observe() {} disconnect() {} })
  vi.mocked(subscribe).mockImplementation((_, listener) => { emit = listener; return vi.fn() })
  vi.mocked(rpc).mockImplementation(async (_, { id, type }) => {
    if (type === 'get_state') emit({
      type: 'extension_ui_request', method: 'setStatus', statusKey: 'pilite-approval', statusText: 'ready',
    })
    const data: Record<string, object> = {
      get_state: { model, messageCount: 0, steeringMode: 'one-at-a-time', followUpMode: 'one-at-a-time' },
      get_available_models: { models: [model] },
      get_entries: { entries: [], leafId: null },
    }
    emit({ type: 'response', id, success: true, data: data[String(type)] })
  })
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
  vi.clearAllMocks()
  localStorage.clear()
})

test('blank welcome previews preferences without starting or stopping a child; opening the menu validates them', async () => {
  localStorage.setItem('pilite.chat.defaultEffort:qa/mock', 'high')
  const idle = render(<Chat {...props()} />)
  await act(() => vi.advanceTimersByTimeAsync(5000))
  expect(idle.container.querySelector('.ch-model')?.textContent).toContain('mock')
  idle.unmount()
  expect(rpc).not.toHaveBeenCalled()
  expect(stop).not.toHaveBeenCalled()

  const chat = new ChatRuntime(props())
  const close = chat.mount()
  await chat.openSelector()
  expect(types()).toEqual(['get_state', 'get_available_models'])
  expect(chat.view).toMatchObject({ menu: 'level', model: 'qa/mock', effort: 'high' })
  close()
  expect(stop).toHaveBeenCalledOnce()

  // Merely loading the catalog (no explicit choice) fills the next welcome preview.
  expect(localStorage.getItem('pilite.chat.defaultModel')).toBeNull()
  vi.mocked(rpc).mockClear()
  const next = render(<Chat {...props()} />)
  const button = next.container.querySelector<HTMLButtonElement>('.ch-model')!
  const label = () => button.querySelector('.ch-truncate')?.textContent
  expect(label()).toBe(model.name)
  expect(rpc).not.toHaveBeenCalled()
  await act(async () => { button.click(); await vi.advanceTimersByTimeAsync(1) })
  expect(label()).toBe(model.name)
  expect(next.container.querySelector('.ch-level-model')?.textContent).toBe(model.name)
  expect(types()).toEqual(['get_state', 'get_available_models'])
})

test('labels follow the qualified selection, skip disabled defaults and refresh from the live catalog', async () => {
  const previous = new ChatRuntime(props())
  previous.choose({ ...model, name: 'Old name' })
  previous.choose({ ...model, provider: 'other', name: 'Another mock' })
  const p = props()
  p.settings.providers.push({ id: 'other' })
  const { container, rerender } = render(<Chat {...p} />)
  const label = () => container.querySelector('.ch-model .ch-truncate')?.textContent
  expect(label()).toBe('Another mock')
  rerender(<Chat {...p} settings={{ ...p.settings, disabled: ['other/mock'] }} />)
  expect(label()).toBe('Old name')
  expect(rpc).not.toHaveBeenCalled()
  await act(async () => {
    container.querySelector<HTMLButtonElement>('.ch-model')!.click()
    await vi.advanceTimersByTimeAsync(1)
  })
  expect(label()).toBe(model.name)
  expect(localStorage.getItem('pilite.chat.defaultModel')).toBe('other/mock')
  const next = render(<Chat {...props()} />)
  expect(next.container.querySelector('.ch-model .ch-truncate')?.textContent).toBe(model.name)
})

test.each(['MacIntel', 'Win32'])('%s fresh tasks share full access across warm-up and send, not across saved choices', async platform => {
  vi.stubGlobal('navigator', { platform })
  const p = props()
  const chat = new ChatRuntime(p)
  expect(chat.view.approval).toBe('full')
  expect(new ChatRuntime({ ...p, welcome: undefined, settings: { ...p.settings, approval: 'ask' } }).view.approval).toBe('ask')
  const close = chat.mount()
  chat.slot.update({ text: '   ' })
  await vi.advanceTimersByTimeAsync(1)
  expect(rpc).not.toHaveBeenCalled()
  chat.slot.update({ text: 'h' })
  chat.slot.update({ text: 'hi' })
  await chat.submit({ text: 'hi', files: [] })
  chat.slot.update({ text: '' })
  await vi.advanceTimersByTimeAsync(0)
  expect(types()).toEqual(['get_state', 'get_available_models', 'prompt'])
  expect(vi.mocked(rpc).mock.calls.every(([, , options]) => options.approval === 'full')).toBe(true)
  close()
  localStorage.setItem(`pilite.chat.${p.session.id}.approval`, 'ask')
  expect(new ChatRuntime(p).view.approval).toBe('ask')
  expect(new ChatRuntime({ ...p, welcome: undefined }).view.approval).toBe('ask')
})

test('effort, model and access menus all follow the model button, independently of draft height', async () => {
  const { container } = render(<Chat {...props()} />)
  const button = container.querySelector<HTMLButtonElement>('.ch-model')!
  const anchor = button.closest('.ch-model-anchor')!
  await act(async () => { button.click(); await vi.advanceTimersByTimeAsync(1) })
  expect(anchor.querySelector('.ch-level')).toBeTruthy()
  act(() => anchor.querySelector<HTMLButtonElement>('.ch-level-model')!.click())
  expect(anchor.querySelector('.ch-models')).toBeTruthy()
  act(() => anchor.querySelector<HTMLButtonElement>('.ch-models footer button')!.click())
  expect(anchor.querySelector('.ch-permissions')).toBeTruthy()
  expect(anchor.querySelector('.ch-level')).toBeNull()
  act(() => button.click())
  expect(anchor.querySelector('.ch-popup')).toBeNull()
})

test('batched deltas render only the live answer, not the composer or transcript; inactive tools stay quiet', async () => {
  const p = props()
  const chat = new ChatRuntime(p)
  const close = chat.mount()
  await chat.submit({ text: 'hi', files: [] })
  const delta = (delta: string) => emit({ type: 'message_update', assistantMessageEvent: { type: 'text_delta', delta } })
  delta('a')
  let renders = 0
  const panel = renderHook(() => { renders++; return useSyncExternalStore(chat.listen, chat.panelSnapshot) })
  const stream = renderHook(() => useSyncExternalStore(chat.listen, chat.streamSnapshot))
  const before = renders
  await act(async () => {
    for (let i = 0; i < 100; i++) {
      delta('x')
      await vi.advanceTimersByTimeAsync(6)
    }
  })
  expect(stream.result.current).toBe('a' + 'x'.repeat(100))
  expect(renders).toBe(before)
  p.active = false
  act(() => emit({ type: 'tool_execution_start', toolName: 'bash', toolCallId: '1', args: {} }))
  expect(renders).toBe(before)
  act(() => emit({ type: 'extension_ui_request', method: 'confirm', id: 'q' }))
  expect(panel.result.current.requests[0]?.id).toBe('q')
  p.active = true
  act(() => emit({ type: 'message_end', message: { role: 'assistant', content: 'final' } }))
  expect(panel.result.current.messages.at(-1)?.text).toBe('final')
  expect(stream.result.current).toBe('')
  close()
})
