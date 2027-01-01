// @vitest-environment jsdom
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { openUrl } from '@tauri-apps/plugin-opener'
import { afterEach, expect, test, vi } from 'vitest'

vi.mock('@tauri-apps/plugin-opener', () => ({ openUrl: vi.fn(async () => {}) }))
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
  vi.unstubAllEnvs()
  vi.resetModules()
})

test('复制版本信息只在按钮处反馈，成功、重试和失败都不插入顶部状态栏', async () => {
  const { default: SettingsPanel, defaultSettings } = await import('../ui/Settings')
  const { versionInfo } = await import('../ui/settingsPages')
  const writeText = vi.fn(async () => {})
  vi.stubGlobal('navigator', { clipboard: { writeText } })
  vi.useFakeTimers()
  render(<SettingsPanel settings={defaultSettings} root="" initialTab="about" onSave={vi.fn()} onClose={vi.fn()} />)
  const button = screen.getByRole('button', { name: '复制版本信息' })
  const copy = () => act(async () => { fireEvent.click(button) })
  await copy()
  expect(writeText).toHaveBeenCalledWith(versionInfo)
  expect(screen.getByRole('button', { name: '已复制' })).toBe(button)
  expect(screen.queryByRole('status')).toBeNull()
  act(() => vi.advanceTimersByTime(1000))
  await copy()
  act(() => vi.advanceTimersByTime(1000))
  expect(screen.getByRole('button', { name: '已复制' })).toBe(button)
  act(() => vi.advanceTimersByTime(500))
  expect(screen.getByRole('button', { name: '复制版本信息' })).toBe(button)
  writeText.mockRejectedValueOnce(Error('busy'))
  await copy()
  expect(screen.getByRole('alert').textContent).toBe('剪贴板正忙，请重试。')
  expect(screen.queryByRole('status')).toBeNull()
  act(() => vi.advanceTimersByTime(3000))
  expect(screen.queryByRole('alert')).toBeNull()
})

test.each(['f19adee01adc5f507c5d43f3a968e045180f39ba', ''])('关于页显示并复制构建版本，提交号为 %s', async (commit) => {
  vi.stubEnv('VITE_BUILD_COMMIT', commit)
  const { AboutPage, versionInfo } = await import('../ui/settingsPages')
  const { defaultSettings } = await import('../ui/Settings')
  render(<AboutPage s={defaultSettings} patch={vi.fn()} notify={vi.fn()} />)
  expect(screen.getByText('基于 Pi 的极简 AI 编程客户端')).toBeTruthy()
  const row = screen.getByText('构建').nextElementSibling!
  const expected = commit ? 'Debug · f19adee' : 'Debug'
  expect(row.textContent).toBe(expected)
  expect(versionInfo).toContain(`(${expected})`)
  if (commit) {
    const link = screen.getByRole('button', { name: commit.slice(0, 7) })
    expect(link.dataset.tip).toBe(commit)
    fireEvent.click(link)
    expect(openUrl).toHaveBeenCalledWith(`https://github.com/song-cc-rock/PiLite/commit/${commit}`)
  } else {
    expect(row.querySelector('button')).toBeNull()
  }
})
