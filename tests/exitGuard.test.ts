// @vitest-environment jsdom
import { expect, test, vi } from 'vitest'
import { exitGuard } from '../ui/exitGuard'

const all = { running: true, drafts: true, dirty: true }
test.each([1, 2, 3])('H03 cancel at step %i preserves the pending work and allows retry', async (stopAt) => {
  let step = 0
  const ask = vi.fn(async () => ++step !== stopAt)
  const quit = vi.fn(async () => {})
  const attempt = exitGuard(() => all, ask, quit)
  await attempt()
  expect(ask).toHaveBeenCalledTimes(stopAt)
  expect(quit).not.toHaveBeenCalled()
  await attempt()
  expect(quit).toHaveBeenCalledTimes(1)
  expect(ask).toHaveBeenCalledTimes(stopAt + 3)
})

test('H03 duplicate quit commands share a guard and new work is checked after dialogs', async () => {
  const state = { running: false, drafts: false, dirty: true }
  const ask = vi.fn(async (text: string) => {
    state.running = true
    return !text.includes('任务')
  })
  const quit = vi.fn(async () => {})
  const attempt = exitGuard(() => state, ask, quit)
  await Promise.all([attempt(), attempt()])
  expect(ask).toHaveBeenCalledTimes(2)
  expect(quit).not.toHaveBeenCalled()
})

test('uninstall goes through the same work guard, cannot arm an update and never persists after cancellation', async () => {
  const quit = vi.fn(async () => {})
  const ask = vi.fn().mockResolvedValueOnce(false).mockResolvedValue(true)
  const attempt = exitGuard(() => all, ask, quit)
  await attempt(false, 'zh-CN')
  expect(quit).not.toHaveBeenCalled()
  await attempt()
  expect(quit).toHaveBeenLastCalledWith(false)
  await attempt(true, 'en')
  expect(quit).toHaveBeenLastCalledWith(false, 'en')
})

test('H03 clean exit does not prompt; failed command can be retried', async () => {
  const quit = vi.fn(async () => {}).mockRejectedValueOnce(Error('offline'))
  const ask = vi.fn(async () => false)
  const attempt = exitGuard(() => ({ running: false, drafts: false, dirty: false }), ask, quit)
  await expect(attempt()).rejects.toThrow('offline')
  await attempt()
  expect(quit).toHaveBeenCalledTimes(2)
  expect(ask).not.toHaveBeenCalled()
})
