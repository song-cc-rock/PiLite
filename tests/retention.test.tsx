// @vitest-environment jsdom
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { defaultSettings } from '../src/Settings'
import type { Session } from '../src/types'
import { App } from '../src/main'

const { modified, recycle } = vi.hoisted(() => ({ modified: vi.fn(), recycle: vi.fn() }))
vi.mock('@tauri-apps/api/core', async (original) => ({
  ...(await original<object>()),
  isTauri: () => true,
  invoke: async (cmd: string, args: Record<string, string>) => {
    if (cmd === 'session_modified') return modified(args.id)
    if (cmd === 'recycle_session') return recycle(args.id)
    if (!['tray_menu', 'enable_exit_guard'].includes(cmd)) throw Error(cmd)
  },
}))
vi.mock('@tauri-apps/api/window', () => ({
  getCurrentWindow: () => ({ onResized: async () => () => {} }),
}))
vi.mock('@tauri-apps/api/event', () => ({ listen: async () => () => {} }))
vi.mock('../src/theme', () => ({ apply: () => {} }))
vi.mock('../src/Terminal', () => ({ default: () => null }))
vi.mock('../src/Chat', () => ({
  default: ({ onBusy }: { onBusy: (busy: boolean) => void }) => (
    <button onClick={() => onBusy(true)}>run</button>
  ),
}))
vi.mock('../src/Sidebar', () => ({
  projectName: () => '',
  default: ({ sessions, select }: { sessions: Session[]; select: (row: Session) => void }) =>
    sessions.map((row) => (
      <button key={row.id} onClick={() => select(row)}>
        {row.id}
      </button>
    )),
}))

const day = 86400000
const now = new Date(2026, 0, 5, 12).getTime()
const row = (id: string, patch: Partial<Session> = {}): Session => ({
  id,
  root: '',
  title: id,
  created: 1,
  updated: 1,
  ...patch,
})
function start(retentionDays: number, sessions: Session[]) {
  localStorage.setItem('sessions', JSON.stringify(sessions))
  render(<App initial={{ ...defaultSettings, retentionDays }} />)
}
function flag(id: string, key: string) {
  act(() => {
    window.dispatchEvent(new CustomEvent(`pilite:${key}`, { detail: { id, [key]: true } }))
  })
}
async function tick(ms = 3000) {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(ms)
  })
}
beforeEach(() => {
  vi.useFakeTimers()
  vi.setSystemTime(now)
  modified.mockReset().mockResolvedValue(1)
  recycle.mockReset().mockResolvedValue(null)
})
afterEach(() => {
  cleanup()
  localStorage.clear()
  vi.useRealTimers()
})

test.each([0, 14])('disabled or unsupported retention %i does not inspect files', async (days) => {
  start(days, [row('old')])
  await tick(day)
  expect(modified).not.toHaveBeenCalled()
  expect(recycle).not.toHaveBeenCalled()
})
test.each([7, 30, 90])('both timestamps must be strictly older than %i days', async (days) => {
  const cutoff = now + 3000 - days * day
  const times: Record<string, number | null> = { boundary: cutoff, recent: now, missing: null }
  modified.mockImplementation((id: string) => (id in times ? times[id] : cutoff - 1))
  start(days, [
    row('old', { updated: cutoff - 1 }),
    row('archive', { archived: true }),
    row('indexBoundary', { updated: cutoff }),
    row('indexRecent', { updated: now }),
    row('boundary'),
    row('recent'),
    row('missing'),
  ])
  await tick()
  expect(recycle.mock.calls).toEqual([['old'], ['archive']])
  expect(JSON.parse(localStorage.getItem('sessions')!).map((s: Session) => s.id)).toEqual([
    'indexBoundary',
    'indexRecent',
    'boundary',
    'recent',
    'missing',
  ])
})
test('protect active, pinned, unread, draft and in-flight rows including archives', async () => {
  start(7, [
    row('active'),
    row('pin', { pinned: true }),
    row('unread', { unread: true }),
    row('done', { completedUnread: true }),
    row('unsent', { archived: true }),
    row('connecting'),
    row('pending'),
  ])
  fireEvent.click(screen.getByText('active'))
  flag('unsent', 'draft')
  flag('connecting', 'connecting')
  flag('pending', 'pending')
  await tick()
  expect(modified).not.toHaveBeenCalled()
  expect(recycle).not.toHaveBeenCalled()
})
test('running in the background protects an expired chat', async () => {
  vi.setSystemTime(now - 8 * day)
  start(7, [row('running'), row('other')])
  fireEvent.click(screen.getByText('running'))
  fireEvent.click(screen.getByText('run'))
  fireEvent.click(screen.getByText('other'))
  vi.setSystemTime(now)
  await tick()
  expect(modified).not.toHaveBeenCalled()
  expect(recycle).not.toHaveBeenCalled()
})
test('draft arriving during an async file check cancels recycling', async () => {
  let finish!: (value: number) => void
  modified.mockReturnValueOnce(
    new Promise<number>((resolve) => {
      finish = resolve
    }),
  )
  start(7, [row('writing')])
  await tick()
  flag('writing', 'draft')
  finish(1)
  await tick()
  expect(recycle).not.toHaveBeenCalled()
  expect(screen.getByText('writing')).toBeTruthy()
})
test('recycle failure keeps the index and retries at midnight', async () => {
  recycle.mockRejectedValueOnce(Error('locked'))
  start(7, [row('locked-file')])
  await tick()
  expect(screen.getByText('locked-file')).toBeTruthy()
  await tick(day / 2)
  expect(recycle.mock.calls).toEqual([['locked-file'], ['locked-file']])
  expect(screen.queryByText('locked-file')).toBeNull()
})
