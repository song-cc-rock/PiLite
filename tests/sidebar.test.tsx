// @vitest-environment jsdom
import { useState, type ComponentProps } from 'react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { act, cleanup, render, fireEvent, screen, waitFor } from '@testing-library/react'
import Sidebar from '../ui/Sidebar'
import type { Session } from '../ui/types'

const { ask, invoke, stop } = vi.hoisted(() => ({ ask: vi.fn(), invoke: vi.fn(), stop: vi.fn() }))
vi.mock('@tauri-apps/api/core', () => ({ invoke }))
vi.mock('@tauri-apps/plugin-dialog', () => ({ ask }))
vi.mock('@tauri-apps/plugin-opener', () => ({ revealItemInDir: vi.fn() }))
vi.mock('../ui/rpc', () => ({ stop }))
beforeEach(() => {
  document.documentElement.lang = 'zh-CN'
  vi.resetAllMocks()
  ask.mockResolvedValue(true)
})
afterEach(() => {
  cleanup()
  vi.useRealTimers()
})
function row(id: string, fields: Partial<Session> = {}): Session {
  return { id, title: id, root: 'project', created: 1, updated: 1, ...fields }
}
type Options = Partial<ComponentProps<typeof Sidebar>>
function mount(initial: Session[], options: Options = {}) {
  const start = vi.fn(),
    error = vi.fn()
  function List(props: Options) {
    const [sessions, setSessions] = useState(initial)
    const [projects, setProjects] = useState([{ root: 'project' }])
    return (
      <Sidebar
        sessions={sessions}
        setSessions={setSessions}
        projects={projects}
        active="current"
        filter=""
        busy={new Set()}
        pending={new Set()}
        drafts={new Set()}
        select={vi.fn()}
        files={vi.fn()}
        start={start}
        error={error}
        fork={vi.fn()}
        setProjects={setProjects}
        {...options}
        {...props}
      />
    )
  }
  const { rerender } = render(<List />)
  return { update: (props: Options) => rerender(<List {...props} />), start, error }
}
const open = (name = 'project') => fireEvent.contextMenu(screen.getByText(name))
const key = (key: string) => fireEvent.keyDown(document, { key })
const click = (name: string) => fireEvent.click(screen.getByText(name))

test('keyboard and more menus, modifier filtering, unread and collapsed indicators', () => {
  const { update } = mount([row('chat')])
  const title = screen.getByRole('button', { name: 'chat' })
  fireEvent.keyDown(title, { key: 'F10', shiftKey: true })
  expect(document.activeElement).toBe(screen.getByText('置顶'))
  key('ArrowDown')
  expect(document.activeElement).toBe(screen.getByText('重命名'))
  fireEvent.keyDown(document, { key: 'U', shiftKey: true })
  expect(screen.getByRole('menu')).toBeTruthy()
  key('u')
  expect(document.activeElement).toBe(title)
  expect(title.getAttribute('aria-description')).toBe('未读')
  click('project')
  expect(screen.getByLabelText('未读')).toBeTruthy()
  update({ busy: new Set(['chat']) })
  expect(screen.queryByLabelText('任务运行中')).toBeNull()
  expect(screen.getByLabelText('未读')).toBeTruthy()
  click('project')
  const session = screen.getByLabelText('任务运行中').closest('.session')!
  expect(session.querySelector('.side-actions')?.hasAttribute('hidden')).toBe(true)
  update({})
  expect(session.querySelector('.side-actions')?.hasAttribute('hidden')).toBe(true)
  open('chat')
  click('标为已读')
  expect(screen.queryByLabelText('未读')).toBeNull()
  expect(session.querySelector('.side-actions')?.hasAttribute('hidden')).toBe(false)
  fireEvent.click(screen.getAllByLabelText('更多操作')[1])
  key('Escape')
  fireEvent.keyDown(title, { key: 'ContextMenu' })
  key('Escape')
  expect(screen.queryByRole('menu')).toBeNull()
})

test('completed unread replaces the trailing spinner and keeps hover actions hidden until read', () => {
  const done = row('done', { unread: true, completedUnread: true })
  const { update } = mount([done], { busy: new Set(['done']) })
  const title = screen.getByRole('button', { name: 'done' })
  expect(title.nextElementSibling?.className).toBe('spin')
  update({ busy: new Set() })
  fireEvent.mouseEnter(title)
  expect(title.nextElementSibling).toBe(screen.getByLabelText('未读'))
  expect(title.parentElement?.querySelector('.side-actions')?.hasAttribute('hidden')).toBe(true)
  update({ busy: new Set(), sessions: [row('done')] })
  expect(title.nextElementSibling?.tagName).toBe('SMALL')
  expect(title.parentElement?.querySelector('.side-actions')?.hasAttribute('hidden')).toBe(false)
})

test('F2 editor survives running changes; Escape cancels, Enter or blur commits', () => {
  const { update } = mount([row('chat')])
  fireEvent.keyDown(screen.getByRole('button', { name: 'chat' }), { key: 'F2' })
  const input = screen.getByRole('textbox')
  fireEvent.change(input, { target: { value: 'cancelled' } })
  update({ busy: new Set(['chat']) })
  expect(screen.getByDisplayValue('cancelled')).toBe(input)
  fireEvent.keyDown(input, { key: 'Escape' })
  open('chat')
  key('r')
  fireEvent.change(screen.getByRole('textbox'), { target: { value: ' new title ' } })
  fireEvent.keyDown(screen.getByRole('textbox'), { key: 'Enter' })
  expect(screen.getByText('new title')).toBeTruthy()
  fireEvent.keyDown(screen.getByRole('button', { name: 'project' }), { key: 'F2' })
  fireEvent.change(screen.getByRole('textbox'), { target: { value: 'renamed' } })
  fireEvent.blur(screen.getByRole('textbox'))
  expect(screen.getByText('renamed')).toBeTruthy()
})

test('archive clears unread/pin, back and restoring last item leave archive view; pin also restores', () => {
  mount([row('chat', { pinned: true, unread: true })])
  open('chat')
  click('归档')
  open()
  click('查看已归档 · 1')
  fireEvent.click(screen.getByLabelText('返回会话'))
  expect(screen.queryByText('chat')).toBeNull()
  open()
  click('查看已归档 · 1')
  open('chat')
  expect(screen.queryByText('标为未读')).toBeNull()
  expect(screen.getByText('置顶')).toBeTruthy()
  key('a')
  expect(screen.getByText('project')).toBeTruthy()
  expect(screen.queryByLabelText('未读')).toBeNull()
  open('chat')
  key('a')
  open()
  click('查看已归档 · 1')
  open('chat')
  key('p')
  open('chat')
  expect(screen.getByText('取消置顶')).toBeTruthy()
})

test('batch archive strictly older than seven days, updates counts and excludes protected rows', () => {
  vi.useFakeTimers()
  const cutoff = Date.now() - 7 * 86400000
  const { update } = mount([
    row('current'),
    row('old', { updated: cutoff - 1 }),
    row('boundary', { updated: cutoff }),
    row('read later', { unread: true }),
    row('pin', { pinned: true }),
    row('done', { archived: true }),
    row('running'),
  ])
  open()
  expect(screen.getByText('归档全部会话 · 3')).toBeTruthy()
  update({ busy: new Set(['running']) })
  expect(screen.getByText('归档全部会话 · 2')).toBeTruthy()
  click('归档 7 天前的会话 · 1')
  expect(screen.queryByText('old')).toBeNull()
  expect(screen.getByText('boundary')).toBeTruthy()
  open()
  click('归档全部会话 · 1')
  for (const id of ['current', 'read later', 'pin', 'running']) expect(screen.getByText(id)).toBeTruthy()
  open()
  click('查看已归档 · 3')
  for (const id of ['old', 'boundary', 'done']) expect(screen.getByText(id)).toBeTruthy()
})

test('single delete cancellation; batch includes archived but skips running, drafts and pending', async () => {
  mount(['chat', 'running', 'draft', 'queued'].map((id) => row(id)).concat(row('done', { archived: true })), {
    busy: new Set(['running']),
    pending: new Set(['queued']),
    drafts: new Set(['draft']),
  })
  for (const id of ['running', 'draft', 'queued']) {
    open(id)
    expect(screen.getByText('删除…').hasAttribute('disabled')).toBe(true)
    key('d')
    key('Escape')
  }
  ask.mockResolvedValueOnce(false)
  open('chat')
  await act(async () => {
    key('d')
  })
  expect(invoke).not.toHaveBeenCalled()
  open()
  click('删除全部会话… · 2')
  await waitFor(() => expect(screen.queryByText('chat')).toBeNull())
  expect(invoke.mock.calls).toEqual([
    ['recycle_session', { id: 'chat' }],
    ['recycle_session', { id: 'done' }],
  ])
})

test('rechecks after confirmation; failure preserves failed and later rows and replaces deleted active', async () => {
  const { update, start, error } = mount(['draft', 'current', 'locked', 'later'].map((id) => row(id)))
  invoke.mockResolvedValueOnce(null).mockRejectedValueOnce(Error('locked'))
  let confirm!: (value: boolean) => void
  ask.mockReturnValueOnce(
    new Promise((resolve) => {
      confirm = resolve
    }),
  )
  open()
  click('删除全部会话… · 4')
  update({ drafts: new Set(['draft']) })
  confirm(true)
  await waitFor(() => expect(error).toHaveBeenCalledOnce())
  expect(stop.mock.calls).toEqual([['current'], ['locked']])
  expect(start).toHaveBeenCalledWith('project')
  expect(screen.queryByText('current')).toBeNull()
  for (const id of ['draft', 'locked', 'later']) expect(screen.getByText(id)).toBeTruthy()
})

test('relative age refreshes and C copies the resolved ID, not the session path', async () => {
  vi.useFakeTimers()
  mount([row('chat', { updated: Date.now() })])
  expect(screen.getByText('刚刚')).toBeTruthy()
  act(() => vi.advanceTimersByTime(60000))
  expect(
    screen.getByText(new Intl.RelativeTimeFormat('zh-CN', { style: 'narrow' }).format(-1, 'minute')),
  ).toBeTruthy()
  const writeText = vi.fn()
  Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText } })
  try {
    invoke.mockResolvedValueOnce('resolved')
    open('chat')
    await act(async () => {
      key('c')
    })
    expect(invoke).toHaveBeenCalledWith('session_identity', { id: 'chat' })
    expect(writeText).toHaveBeenCalledWith('resolved')
  } finally {
    Reflect.deleteProperty(navigator, 'clipboard')
  }
})
