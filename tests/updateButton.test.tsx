// @vitest-environment jsdom
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, expect, test, vi } from 'vitest'
import logo from '../assets/Pi.svg'
import { UpdateButton } from '../ui/UpdateButton'
import { exitGuard } from '../ui/exitGuard'

const { invoke, listen } = vi.hoisted(() => ({ invoke: vi.fn(), listen: vi.fn() }))
vi.mock('@tauri-apps/api/core', () => ({ invoke }))
vi.mock('@tauri-apps/api/event', () => ({ listen }))
afterEach(() => { cleanup(); vi.restoreAllMocks() })

test('hidden until available, then download, pause, resume and defer; ready dialog waits for focus', async () => {
  let status = { version: '', phase: '', progress: null as number | null }
  invoke.mockImplementation(async () => status)
  listen.mockResolvedValue(() => {})
  const focus = vi.spyOn(document, 'hasFocus').mockReturnValue(false)
  HTMLDialogElement.prototype.showModal = function () { this.open = true }
  HTMLDialogElement.prototype.close = function () { this.open = false }
  const quit = vi.fn()
  const directory = 'D:\\PiLite\\data'
  render(<UpdateButton directory={directory} quit={quit} />)
  await waitFor(() => expect(invoke).toHaveBeenCalledWith('update_status'))
  expect(screen.queryByRole('button')).toBeNull()
  function change(phase: string, progress: number | null = null) {
    status = { version: '0.3.5', phase, progress }
    act(() => listen.mock.calls[0][1]({ payload: status }))
  }
  change('available')
  const button = screen.getByRole('button', { name: /下载更新 · v0.3.5/ })
  fireEvent.click(button)
  expect(invoke).toHaveBeenLastCalledWith('update_click')
  change('downloading', 42)
  expect(screen.getByRole('button', { name: /42% · 点击暂停/ })).toBe(button)
  fireEvent.click(button)
  change('paused', 42)
  expect(screen.getByRole('button', { name: /42% · 点击继续/ })).toBe(button)
  fireEvent.click(button)
  change('verifying')
  change('ready')
  expect(screen.queryByRole('dialog')).toBeNull()
  focus.mockReturnValue(true)
  fireEvent.focus(window)
  const dialog = await screen.findByRole('dialog', { name: '更新已就绪' })
  expect(dialog.querySelector('img')?.getAttribute('src')).toBe(logo)
  expect(screen.getByText(directory).dataset.tip).toBe(directory)
  expect(screen.queryByRole('button', { name: '关闭' })).toBeNull()
  fireEvent(dialog, new Event('cancel', { cancelable: true }))
  expect(screen.queryByRole('dialog')).toBeNull()
  fireEvent.click(button)
  fireEvent.click(screen.getByText('稍后更新'))
  await act(async () => { fireEvent.focus(window) })
  expect(screen.queryByRole('dialog')).toBeNull()
  expect(quit).not.toHaveBeenCalled()
  fireEvent.click(button)
  fireEvent.click(screen.getByRole('button', { name: '更新方式' }))
  expect(screen.getByRole('button', { name: '更新并重启', pressed: true })).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: '更新并关闭', pressed: false }))
  fireEvent.click(screen.getByText('更新并关闭'))
  expect(quit).toHaveBeenCalledWith(false)
  fireEvent.click(button)
  fireEvent.click(screen.getByText('更新并重启'))
  expect(quit).toHaveBeenLastCalledWith(true)
})

test.each([['mac-location', /可写的“应用程序”/], ['mac-bundle', /原版本未更改/]])('Mac update failures explain the recovery path: %s', async (error, name) => {
  invoke.mockResolvedValue({ phase: 'failed', version: '0.4.0', error, progress: null })
  listen.mockResolvedValue(() => {})
  const quit = vi.fn()
  render(<UpdateButton directory="" quit={quit} />)
  fireEvent.click(await screen.findByRole('button', { name }))
  expect(invoke).toHaveBeenLastCalledWith('update_click')
  expect(quit).not.toHaveBeenCalled()
})

test('canceling an update exit does not arm restart for the next normal exit', async () => {
  const quit = vi.fn()
  const ask = vi.fn().mockResolvedValueOnce(false).mockResolvedValue(true)
  const exit = exitGuard(() => ({ dirty: true, running: false, drafts: false }), ask, quit)
  await exit(true)
  expect(quit).not.toHaveBeenCalled()
  await exit()
  expect(quit).toHaveBeenCalledWith(false)
})
