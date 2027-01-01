// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { invoke } from '@tauri-apps/api/core'
import SettingsPanel, { defaultSettings } from '../ui/Settings'
import { t } from '../ui/i18n'
import { cachedModelName } from '../ui/modelPreferences'

vi.mock('@tauri-apps/api/core', () => ({ invoke: vi.fn() }))
const catalog = JSON.stringify({
  Builtins: ['one', 'two'].map((name) => ({ Id: 'anthropic/' + name, Name: name, ContextWindow: 128000 })),
  Auth: {}, Available: [], Reserved: [],
})
function panel(tab = 'general', onUninstall?: () => Promise<void>) {
  const save = vi.fn(), close = vi.fn()
  const providers = [{ id: 'anthropic', name: 'Anthropic', api: 'api_key', endpoint: 'anthropic', apiKey: 'old', models: [] }]
  render(<SettingsPanel settings={{ ...defaultSettings, providers, defaultProvider: 'anthropic' }}
    initialTab={tab} onClose={close} onSave={save} onUninstall={onUninstall} root="" />)
  return { save, close }
}
const click = (name: string) => fireEvent.click(screen.getByRole('button', { name }))
beforeEach(() => { document.documentElement.lang = 'zh-CN' })
afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
  vi.resetAllMocks()
  localStorage.clear()
})

test.each(['MacIntel', 'Win32'])('PowerShell toggle is Windows-only (%s)', (platform) => {
  vi.spyOn(navigator, 'platform', 'get').mockReturnValue(platform)
  const { save } = panel()
  click('工具与网络')
  const toggle = screen.queryByRole('switch', { name: '使用 PowerShell 替代 Bash' })
  expect(!!toggle).toBe(platform === 'Win32')
  if (toggle) {
    fireEvent.click(toggle)
    expect(save.mock.lastCall![0].usePowerShell).toBe(true)
  }
})

test('macOS names the actual cache and uses Finder and Trash for file actions', async () => {
  vi.spyOn(navigator, 'platform', 'get').mockReturnValue('MacIntel')
  vi.mocked(invoke).mockResolvedValue({ temp: 0, webview: 1024, partial: false })
  panel()
  click('存储与清理')
  await screen.findByText('WebKit 缓存（估算）')
  expect(screen.queryByText('WebView2 缓存')).toBeNull()
  click('立即清理缓存')
  await screen.findByText('已清理可用缓存。')
  expect(t('在资源管理器中显示')).toBe('在访达中显示')
  expect(t('移入回收站')).toBe('移入废纸篓')
  document.documentElement.lang = 'en'
  expect(t('在资源管理器中打开')).toBe('Open in Finder')
  expect(t('移入回收站')).toBe('Move to Trash')
})

test.each(['MacIntel', 'Win32'])('only the Mac storage panel can request the native uninstall prompt (%s)', async platform => {
  vi.spyOn(navigator, 'platform', 'get').mockReturnValue(platform)
  vi.mocked(invoke).mockResolvedValue({ temp: 0, webview: 0, partial: false })
  const uninstall = vi.fn().mockRejectedValue('mac-location')
  panel('general', uninstall)
  click('存储与清理')
  await screen.findByText('工具临时文件')
  const button = screen.queryByRole('button', { name: '卸载 PiLite…' })
  expect(!!button).toBe(platform === 'MacIntel')
  if (!button) return
  fireEvent.click(button)
  await screen.findByText('请从“应用程序”文件夹启动 PiLite 后再卸载。')
  expect(uninstall).toHaveBeenCalledWith()
})

test('invalid proxy input stays local when other settings change', () => {
  const { save } = panel()
  click('工具与网络')
  const proxy = screen.getByLabelText('代理地址')
  fireEvent.change(proxy, { target: { value: 'http://' } })
  expect(save).not.toHaveBeenCalled()
  fireEvent.click(screen.getByRole('switch', { name: '网络代理' }))
  expect(save.mock.lastCall![0]).toMatchObject({ systemProxy: false, proxyUrl: '' })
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

test('the settings catalog refreshes the preferred label without changing the selection', async () => {
  localStorage.setItem('pilite.chat.defaultModel', 'anthropic/one')
  vi.mocked(invoke).mockResolvedValue(JSON.stringify({
    ...JSON.parse(catalog), Available: [{ Id: 'anthropic/one', Name: 'Model One' }],
  }))
  const { save } = panel('models')
  await screen.findByText('two')
  expect(cachedModelName('anthropic/one')).toBe('Model One')
  expect(cachedModelName('anthropic/two')).toBeNull()
  expect(localStorage.getItem('pilite.chat.defaultModel')).toBe('anthropic/one')
  expect(save).not.toHaveBeenCalled()
})

test('settings save immediately while model credentials require inline confirmation', async () => {
  vi.mocked(invoke).mockResolvedValue(catalog)
  const { save } = panel()
  click('对话')
  fireEvent.click(screen.getByRole('switch', { name: '手动压缩上下文' }))
  fireEvent.click(screen.getByRole('tab', { name: '模型' }))
  await screen.findByText('two')
  expect(document.querySelector('.st-footer')).toBeNull()
  const input = screen.getByLabelText('API 密钥')
  fireEvent.change(input, { target: { value: 'new' } })
  expect(save.mock.lastCall![0]).toMatchObject({ manualCompaction: true, providers: [{ apiKey: 'old' }] })
  click('保存')
  expect(save.mock.lastCall![0].providers[0].apiKey).toBe('new')
  fireEvent.change(input, { target: { value: 'unsubmitted' } })
  localStorage.setItem('pilite.chat.defaultModel', 'anthropic/one')
  fireEvent.click(screen.getByRole('switch', { name: '启用 one' }))
  fireEvent.change(screen.getByLabelText('上下文窗口 · two'), { target: { value: '4096' } })
  expect(save.mock.lastCall![0]).toMatchObject({
    providers: [{ apiKey: 'new' }], disabled: ['anthropic/one'], windows: { 'anthropic/two': 4096 }, manualCompaction: true,
  })
  save.mockClear()
  click('关闭设置')
  expect(save).not.toHaveBeenCalled()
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
