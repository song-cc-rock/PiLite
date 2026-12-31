// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { invoke } from '@tauri-apps/api/core'
import SettingsPanel, { defaultSettings } from '../ui/Settings'

vi.mock('@tauri-apps/api/core', () => ({ invoke: vi.fn() }))
function panel(tab = 'general') {
  const save = vi.fn(), close = vi.fn()
  const providers = [{ id: 'anthropic', name: 'Anthropic', api: 'api_key', endpoint: 'anthropic', apiKey: 'old', models: [] }]
  render(<SettingsPanel settings={{ ...defaultSettings, providers, defaultProvider: 'anthropic' }}
    initialTab={tab} onClose={close} onSave={save} onPreview={vi.fn()} root="" />)
  return { save, close }
}
const click = (name: string) => fireEvent.click(screen.getByRole('button', { name }))
beforeEach(() => { document.documentElement.lang = 'zh-CN' })
afterEach(() => {
  cleanup()
  vi.resetAllMocks()
  localStorage.clear()
})

test('storage measures on demand, serializes clears and refreshes usage without saving settings', async () => {
  const read = vi.mocked(invoke)
  read.mockResolvedValueOnce({ temp: 1024, webview: 3145728, partial: false })
  const { save } = panel()
  expect(read).not.toHaveBeenCalled()
  click('存储与清理')
  await screen.findByText('3.0 MB')
  expect(screen.getByText('1.0 KB')).toBeTruthy()
  expect(read).toHaveBeenCalledWith('cache_info', { clean: false })
  let resolve!: (value: unknown) => void
  read.mockReturnValueOnce(new Promise((done) => { resolve = done }))
  click('立即清理缓存')
  click('立即清理缓存')
  expect(read).toHaveBeenCalledTimes(2)
  expect(read).toHaveBeenLastCalledWith('cache_info', { clean: true })
  resolve({ temp: 0, webview: 333, partial: true })
  await screen.findByText('333 B')
  expect(screen.getByText('0 B')).toBeTruthy()
  expect(screen.getByText(/部分缓存/)).toBeTruthy()
  read.mockResolvedValueOnce({ temp: 27, webview: null, partial: false })
  click('刷新')
  await screen.findByText('27 B')
  expect(screen.queryByText('WebView2 缓存')).toBeNull()
  click('关闭设置')
  expect(save).not.toHaveBeenCalled()
})
