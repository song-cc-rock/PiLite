// @vitest-environment jsdom
import { afterEach, beforeAll, expect, test, vi } from 'vitest'
import { cleanup, render, fireEvent, screen } from '@testing-library/react'
import { defaultSettings } from '../src/Settings'
import type { Session } from '../src/types'
import Sidebar from '../src/Sidebar'

vi.mock('../src/rpc', () => ({
  subscribe: () => () => {},
  stop: async () => {},
  rpc: async () => {
    throw Error('offline')
  },
}))
vi.mock('../src/Terminal', () => ({ default: () => null }))
vi.mock('@tauri-apps/api/core', async (original) => ({
  ...(await original<object>()),
  isTauri: () => false,
  invoke: vi.fn(async () => null),
}))
beforeAll(() => {
  document.documentElement.lang = 'zh-CN'
  vi.stubGlobal(
    'ResizeObserver',
    class {
      observe() {}
      disconnect() {}
    },
  )
  vi.stubGlobal('matchMedia', () => ({ matches: false }))
})
afterEach(() => {
  cleanup()
  localStorage.clear()
})
test('welcome, settings theme preview and discard, navigation and search', async () => {
  const { App } = await import('../src/main')
  render(<App initial={defaultSettings} />)
  expect(screen.getByText('选择项目')).toBeTruthy()
  fireEvent.click(screen.getByText('设置'))
  expect(screen.getAllByRole('tab')).toHaveLength(8)
  fireEvent.click(screen.getByText('深色'))
  expect(document.documentElement.style.getPropertyValue('--surface')).toBe('#1A1A1A')
  for (const label of ['对话', '存储与清理', '通知与提示', '工具与网络'])
    fireEvent.click(screen.getByText(label))
  fireEvent.click(screen.getByLabelText('关闭设置'))
  expect(document.documentElement.style.getPropertyValue('--surface')).toBe('#FFFFFF')
  fireEvent.keyDown(window, { key: 'k', ctrlKey: true })
  expect(screen.getByPlaceholderText('搜索会话')).toBeTruthy()
  fireEvent.keyDown(window, { key: 'Escape' })
  expect(screen.queryByPlaceholderText('搜索会话')).toBeNull()
})
test('project menu includes independent chats in collapse/expand, Alt does not dismiss it', () => {
  const sessions: Session[] = ['A', 'B', ''].map((root, i) => ({
    root,
    id: String(i),
    title: 'row' + i,
    created: 1,
    updated: 1,
  }))
  const noop = vi.fn()
  render(
    <Sidebar
      sessions={sessions}
      projects={[{ root: 'A' }, { root: 'B' }]}
      busy={new Set()}
      pending={new Set()}
      drafts={new Set()}
      filter=""
      active="0"
      setProjects={noop}
      setSessions={noop}
      select={noop}
      start={noop}
      files={noop}
      fork={noop}
      error={noop}
    />,
  )
  fireEvent.contextMenu(screen.getByText('A'))
  fireEvent.keyDown(document, { key: 'Alt', altKey: true })
  fireEvent.click(screen.getByText('折叠其他项目'))
  expect(screen.getByText('row0')).toBeTruthy()
  expect(screen.queryByText('row1')).toBeNull()
  expect(screen.queryByText('row2')).toBeNull()
  fireEvent.contextMenu(screen.getByText('会话'))
  fireEvent.click(screen.getByText('展开全部项目'))
  expect(screen.getByText('row1')).toBeTruthy()
  expect(screen.getByText('row2')).toBeTruthy()
})
