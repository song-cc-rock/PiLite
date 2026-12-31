// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { openUrl } from '@tauri-apps/plugin-opener'
import { afterEach, expect, test, vi } from 'vitest'

vi.mock('@tauri-apps/plugin-opener', () => ({ openUrl: vi.fn(async () => {}) }))
afterEach(() => {
  cleanup()
  vi.unstubAllEnvs()
  vi.resetModules()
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
