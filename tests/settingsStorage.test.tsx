// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { invoke } from '@tauri-apps/api/core'
import SettingsPanel, { defaultSettings } from '../ui/Settings'

vi.mock('@tauri-apps/api/core', () => ({ invoke: vi.fn() }))
const catalog = JSON.stringify({
  Builtins: ['one', 'two'].map((name) => ({ Id: 'anthropic/' + name, Name: name, ContextWindow: 128000 })),
  Auth: {}, Available: [], Reserved: [],
})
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

test('models have one inline Save, closing persists accepted changes but not drafts or other unsaved tabs', async () => {
  vi.mocked(invoke).mockResolvedValue(catalog)
  const { save } = panel()
  click('对话')
  fireEvent.click(screen.getByRole('switch', { name: '手动压缩上下文' }))
  fireEvent.click(screen.getByRole('tab', { name: '模型' }))
  await screen.findByText('two')
  expect(document.querySelector('.st-footer')).toBeNull()
  const input = screen.getByLabelText('API 密钥')
  fireEvent.change(input, { target: { value: 'new' } })
  click('保存')
  expect(save).not.toHaveBeenCalled()
  fireEvent.change(input, { target: { value: 'unsubmitted' } })
  localStorage.setItem('pilite.chat.defaultModel', 'anthropic/one')
  fireEvent.click(screen.getByRole('switch', { name: '启用 one' }))
  fireEvent.change(screen.getByLabelText('上下文窗口 · two'), { target: { value: '4096' } })
  click('关闭设置')
  expect(save).toHaveBeenCalledOnce()
  expect(save.mock.calls[0][0]).toMatchObject({
    providers: [{ apiKey: 'new' }], disabled: ['anthropic/one'], windows: { 'anthropic/two': 4096 }, manualCompaction: false,
  })
  expect(localStorage.getItem('pilite.chat.defaultModel')).toBeNull()
})

test('Escape never submits a pending key; a catalog failure alone cannot prevent closing', async () => {
  vi.mocked(invoke).mockRejectedValue(Error('offline'))
  const { save, close } = panel('models')
  await screen.findByText('Error: offline')
  const input = screen.getByLabelText('API 密钥')
  fireEvent.change(input, { target: { value: 'draft' } })
  fireEvent.keyDown(input, { key: 'Escape' })
  await waitFor(() => expect(close).toHaveBeenCalledOnce())
  expect(save).not.toHaveBeenCalled()
})
