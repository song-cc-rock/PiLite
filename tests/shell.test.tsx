// @vitest-environment jsdom
import { afterEach, beforeAll, expect, test, vi } from 'vitest'
import { cleanup, render, fireEvent, screen, within } from '@testing-library/react'
import { invoke } from '@tauri-apps/api/core'
import { defaultSettings } from '../ui/Settings'
import type { Session } from '../ui/types'
import Sidebar from '../ui/Sidebar'

vi.mock('../ui/rpc', () => ({
  subscribe: () => () => {},
  stop: async () => {},
  rpc: async () => {
    throw Error('offline')
  },
}))
const loadTerminal = vi.hoisted(() => vi.fn())
const loadEditor = vi.hoisted(() => vi.fn())
vi.mock('@uiw/react-codemirror', () => {
  loadEditor()
  return { default: ({ value }: { value: string }) => <span>{value}</span> }
})
vi.mock('../ui/Terminal', () => {
  loadTerminal()
  return { default: ({ root }: { root: string }) => <span>终端 {root}</span> }
})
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
  vi.mocked(invoke).mockReset()
})
test('欢迎页复用工作区索引，更新当前分支，切换到非 Git 项目时清空分支', async () => {
  const { App } = await import('../ui/main')
  localStorage.setItem('projects', JSON.stringify([{ root: 'A' }, { root: 'B' }]))
  let branch = 'main'
  const scans: string[] = []
  vi.mocked(invoke).mockImplementation(async (_, { root, request }: any) => {
    if (request.op === 'list') return []
    if (request.op === 'index') {
      scans.push(root)
      return root === 'A' ? { current: branch, changes: {}, branches: {}, trees: [], ignored: [] } : null
    }
  })
  const { container } = render(<App initial={defaultSettings} />)
  const welcome = () => within(container.querySelector<HTMLElement>('.welcome')!)
  function choose(root: string) {
    fireEvent.click(container.querySelector('.welcome .pill')!)
    fireEvent.click(within(container.querySelector<HTMLElement>('.picker')!).getByTitle(root))
  }
  choose('A')
  await welcome().findByText('main')
  expect(scans).toEqual(['A'])
  branch = 'next'
  fireEvent.focus(window)
  await welcome().findByText('next')
  expect(scans).toEqual(['A', 'A'])
  branch = 'local'
  choose('A')
  await welcome().findByText('local')
  choose('B')
  expect(welcome().queryByText('local')).toBeNull()
  expect(scans).toEqual(['A', 'A', 'A', 'B'])
})
test('首次打开终端和文本文件时才加载相应模块', async () => {
  const { App } = await import('../ui/main')
  vi.mocked(invoke).mockImplementation(async (cmd, args: any) => {
    if (cmd === 'choose_project') return 'A'
    if (args?.request.op === 'list') return [{ path: 'a.ts', dir: false }]
    if (args?.request.op === 'read') return { text: 'const a = 1', size: 11 }
    return null
  })
  render(<App initial={defaultSettings} />)
  fireEvent.click(screen.getByText('选择项目'))
  fireEvent.click(screen.getByText('打开项目…'))
  const open = await screen.findByTitle('打开终端')
  expect(loadTerminal).not.toHaveBeenCalled()
  fireEvent.click(open)
  const terminal = await screen.findByText('终端 A')
  expect(terminal.closest('.document-host')).not.toBeNull()
  expect(terminal.closest('main')).toBeNull()
  expect(screen.getByLabelText('关闭 终端').closest('.file-tab')).not.toBeNull()
  expect(loadTerminal).toHaveBeenCalledTimes(1)
  expect(loadEditor).not.toHaveBeenCalled()
  fireEvent.click(screen.getByText('a.ts'))
  await screen.findByText('const a = 1', {}, { timeout: 3000 })
  expect(loadEditor).toHaveBeenCalledTimes(1)
  expect(terminal.closest('.term-host')?.hasAttribute('hidden')).toBe(true)
  expect(document.querySelectorAll('.file-tab')).toHaveLength(2)
  fireEvent.click(screen.getByLabelText('关闭 a.ts'))
  expect(screen.getByText('终端 A')).toBe(terminal)
  expect(terminal.closest('.term-host')?.hasAttribute('hidden')).toBe(false)
  fireEvent.click(screen.getByLabelText('关闭 终端'))
  expect(screen.queryByText('终端 A')).toBeNull()
})
test('welcome, settings theme preview and discard, navigation and search', async () => {
  const { App } = await import('../ui/main')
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
