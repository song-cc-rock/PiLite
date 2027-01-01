// @vitest-environment jsdom
import { afterEach, beforeAll, expect, test, vi } from 'vitest'
import { cleanup, render, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { invoke } from '@tauri-apps/api/core'
import { defaultSettings } from '../ui/defaultSettings'
import type { Session } from '../ui/types'
import Sidebar from '../ui/Sidebar'
import baseConfig from '../client/tauri.conf.json'
import macConfig from '../client/tauri.macos.conf.json'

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
test('macOS 原生窗口按钮保留标题栏拖拽区，Windows 仍显示自绘控件', async () => {
  const { App } = await import('../ui/main')
  // Tauri replaces the entire windows array when applying a platform override.
  const [base] = baseConfig.app.windows
  const [mac] = macConfig.app.windows
  expect(base.decorations).toBe(false)
  expect(mac).toMatchObject({
    ...base,
    decorations: true,
    titleBarStyle: 'Overlay',
    hiddenTitle: true,
    trafficLightPosition: { x: 14, y: 19 },
  })

  const { container, rerender } = render(<App initial={defaultSettings} systemControls={mac.decorations} />)
  const toolbar = container.querySelector<HTMLElement>('.mac-toolbar[data-tauri-drag-region]')!
  expect(container.querySelector('.titlebar, .side-head, .crumbs')).toBeNull()
  const leading = toolbar.querySelector<HTMLElement>('.mac-leading[data-tauri-drag-region]')!
  expect(within(leading).getAllByRole('button').slice(0, 3).map((b) => b.getAttribute('aria-label'))).toEqual([
    '显示或隐藏侧栏 (⌘B)', '搜索会话 (⌘K)', '新建任务 (⌘N)',
  ])
  expect(document.querySelector('[data-tip="设置 (⌘,)"]')).toBeTruthy()
  fireEvent.click(within(toolbar).getByLabelText('显示或隐藏侧栏 (⌘B)'))
  expect(container.querySelector('aside')!.hidden).toBe(true)
  fireEvent.click(within(toolbar).getByLabelText('搜索会话 (⌘K)'))
  expect(container.querySelector('aside')!.hidden).toBe(false)
  expect(screen.getByPlaceholderText('搜索会话')).toBe(document.activeElement)
  fireEvent.keyDown(window, { key: 'Escape' })
  expect(screen.queryByPlaceholderText('搜索会话')).toBeNull()
  const project = within(toolbar).getByRole('button', { name: '选择项目' })
  fireEvent.click(project)
  fireEvent.keyDown(screen.getByPlaceholderText('搜索项目'), { key: 'Escape' })
  expect(screen.queryByPlaceholderText('搜索项目')).toBeNull()
  expect(document.activeElement).toBe(project)

  rerender(<App initial={defaultSettings} systemControls={base.decorations} />)
  expect(container.querySelector('.mac-toolbar')).toBeNull()
  const bar = container.querySelector<HTMLElement>('.titlebar[data-tauri-drag-region]')!
  expect(bar.querySelector('img')).not.toBeNull()
  expect(within(bar).getAllByRole('button').map((b) => b.getAttribute('aria-label'))).toEqual([
    '最小化', '最大化', '关闭',
  ])
})
test('macOS 会话后退和前进按访问顺序切换，新建任务清除前进记录', async () => {
  const { App } = await import('../ui/main')
  localStorage.setItem('sessions', JSON.stringify([
    { id: 'a', root: '', title: '会话甲', created: 1, updated: 2 },
    { id: 'b', root: '', title: '会话乙', created: 1, updated: 1 },
  ]))
  const { container } = render(<App initial={defaultSettings} systemControls />)
  const toolbar = within(container.querySelector<HTMLElement>('.mac-toolbar')!)
  const back = toolbar.getByRole('button', { name: '后退' }) as HTMLButtonElement
  const next = toolbar.getByRole('button', { name: '前进' }) as HTMLButtonElement
  expect(back.disabled).toBe(true)
  fireEvent.click(screen.getByRole('button', { name: '会话甲' }))
  fireEvent.click(screen.getByRole('button', { name: '会话乙' }))
  fireEvent.click(back)
  expect(toolbar.getByText('会话甲')).toBeTruthy()
  fireEvent.click(next)
  expect(toolbar.getByText('会话乙')).toBeTruthy()
  fireEvent.click(back)
  fireEvent.click(toolbar.getByLabelText('新建任务 (⌘N)'))
  expect(next.disabled).toBe(true)
  fireEvent.click(back)
  expect(toolbar.getByText('会话甲')).toBeTruthy()
})
test('divider drags preview the latest width once per frame and persist only on release', async () => {
  const { App } = await import('../ui/main')
  const { container } = render(<App initial={defaultSettings} systemControls />)
  const shell = container.querySelector<HTMLElement>('.shell')!
  const handle = container.querySelector<HTMLElement>('.side > .divider')!
  handle.setPointerCapture = vi.fn()
  const frame = vi.spyOn(window, 'requestAnimationFrame').mockReturnValue(1)
  try {
    fireEvent.pointerDown(handle, { button: 0, isPrimary: true, pointerId: 1, clientX: 286 })
    for (const clientX of [290, 306, 320]) fireEvent.pointerMove(handle, { pointerId: 1, clientX })
    expect(frame).toHaveBeenCalledOnce()
    frame.mock.calls[0][0](0)
    expect(shell.style.getPropertyValue('--side-width')).toBe('320px')
    expect(localStorage.getItem('sideWidth')).toBe('286')
    fireEvent.pointerMove(handle, { pointerId: 1, clientX: 340 })
    fireEvent.lostPointerCapture(handle, { pointerId: 1 })
    expect(localStorage.getItem('sideWidth')).toBe('340')
    fireEvent.keyDown(handle, { key: 'Home' })
    expect(localStorage.getItem('sideWidth')).toBe('220')
  } finally {
    frame.mockRestore()
  }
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
    fireEvent.click(container.querySelector(`.picker [data-tip="${root}"]`)!)
  }
  choose('A')
  await welcome().findByText('main')
  expect(scans).toEqual(['A'])
  branch = 'next'
  fireEvent.focus(window)
  fireEvent.focus(window)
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
  const open = await screen.findByLabelText('打开终端')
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
test.each([false, true])('预览区放大、收起和恢复不关闭标签或终端，关闭最后一个标签退出放大 (systemControls=%s)', async (systemControls) => {
  const { App } = await import('../ui/main')
  vi.mocked(invoke).mockImplementation(async (_, args: any) => {
    if (args?.request?.op === 'list') return [{ path: 'a.ts', dir: false }]
    if (args?.request?.op === 'read') return { text: 'const n = 2', size: 11 }
    return null
  })
  localStorage.setItem('projects', JSON.stringify([{ root: 'A' }]))
  const { container } = render(<App initial={defaultSettings} systemControls={systemControls} />)
  const pane = container.querySelector<HTMLElement>('.document-host')!
  const chat = container.querySelector('main')!
  const side = container.querySelector('aside')!
  const expand = () => fireEvent.click(screen.getByLabelText('切换放大'))
  const toggle = () => fireEvent.click(screen.getByLabelText('切换文件面板'))
  fireEvent.click(container.querySelector('.mac-project') ?? screen.getByText('选择项目'))
  fireEvent.click(container.querySelector('.picker [data-tip="A"]')!)
  fireEvent.click(await screen.findByLabelText('打开终端'))
  expect(container.querySelector('.mac-toolbar [aria-label="终端"]')).toBeNull()
  expect(screen.getByLabelText('切换放大').nextElementSibling).toBe(screen.getByLabelText('切换文件面板'))
  const terminal = await screen.findByText('终端 A')
  expand()
  expect(side.hidden && chat.hidden).toBe(true)
  expect(pane.querySelector('.divider')).toBeNull()
  toggle()
  expect(pane.hidden).toBe(true)
  expect(side.hidden || chat.hidden).toBe(false)
  expect(container.querySelector(systemControls ? '.mac-toolbar .pane-toggle' : 'main .pane-toggle')).not.toBeNull()
  fireEvent.keyDown(window, { key: '`', ctrlKey: true })
  expect(pane.hidden).toBe(false)
  expect(screen.getByText('终端 A')).toBe(terminal)
  fireEvent.click(await screen.findByText('a.ts'))
  const editor = await screen.findByText('const n = 2')
  toggle()
  toggle()
  expect(screen.getByText('const n = 2')).toBe(editor)
  expect(pane.querySelectorAll('.file-tab')).toHaveLength(2)
  fireEvent.keyDown(window, { key: 'b', ctrlKey: true })
  expand()
  fireEvent.keyDown(window, { key: 'Escape' })
  expect(side.hidden).toBe(true)
  expect(chat.hidden).toBe(false)
  fireEvent.click(screen.getByLabelText('关闭 终端'))
  expand()
  fireEvent.click(screen.getByLabelText('关闭 a.ts'))
  expect(pane.hidden).toBe(true)
  expect(chat.hidden).toBe(false)
  expect(screen.queryByLabelText('切换文件面板')).toBeNull()
})

test('welcome, settings theme persists on close, navigation and search', async () => {
  const { App } = await import('../ui/main')
  render(<App initial={defaultSettings} />)
  expect(screen.getByText('选择项目')).toBeTruthy()
  fireEvent.click(screen.getByText('设置'))
  expect(await screen.findAllByRole('tab')).toHaveLength(8)
  fireEvent.click(screen.getByRole('button', { name: 'PiLite Dark' }))
  expect(document.documentElement.style.getPropertyValue('--surface')).toBe('#1A1A1A')
  for (const label of ['对话', '存储与清理', '通知与提示', '工具与网络'])
    fireEvent.click(screen.getByText(label))
  expect(screen.queryByText('保存')).toBeNull()
  fireEvent.click(screen.getByLabelText('关闭设置'))
  expect(document.documentElement.style.getPropertyValue('--surface')).toBe('#1A1A1A')
  fireEvent.keyDown(window, { key: 'k', ctrlKey: true })
  expect(screen.getByPlaceholderText('搜索会话')).toBeTruthy()
  fireEvent.keyDown(window, { key: 'Escape' })
  expect(screen.queryByPlaceholderText('搜索会话')).toBeNull()
})

test('theme cards retain all palettes and expose the current extra theme when collapsed', async () => {
  const { App } = await import('../ui/main')
  render(<App initial={{ ...defaultSettings, theme: '暮紫' }} />)
  fireEvent.click(screen.getByText('设置'))
  const themes = within(await screen.findByRole('group', { name: '主题' }))
  const extra = themes.getByRole('button', { name: '暮紫', current: true })
  expect(themes.getAllByRole('button')).toHaveLength(4)
  fireEvent.click(extra)
  expect(themes.getAllByRole('button')).toHaveLength(15)
  expect(themes.getByRole('button', { name: '暮紫', pressed: true })).toBeTruthy()
  fireEvent.click(themes.getByText('高对比深色'))
  expect(document.documentElement.style.getPropertyValue('--surface')).toBe('#000000')
  fireEvent.click(themes.getByRole('button', { name: '更多主题', expanded: true }))
  expect(themes.getByRole('button', { name: '高对比深色', current: true })).toBeTruthy()
  fireEvent.click(themes.getByText('PiLite White'))
  expect(document.documentElement.style.getPropertyValue('--surface')).toBe('#FFFFFF')
  expect(screen.getByRole('dialog')).toBeTruthy()
  await waitFor(() => expect(invoke).toHaveBeenCalledWith('save_settings', { settings: expect.objectContaining({ theme: '浅色' }) }))
})

test('accent and theme persist on Escape and save valid custom colors only', async () => {
  const { App } = await import('../ui/main')
  render(<App initial={defaultSettings} />)
  const css = (key: string) => document.documentElement.style.getPropertyValue('--' + key)
  const choose = (name: string) => {
    fireEvent.click(screen.getByLabelText('强调色'))
    fireEvent.click(screen.getByRole('option', { name }))
  }
  fireEvent.click(screen.getByText('设置'))
  fireEvent.click(await screen.findByLabelText('强调色'))
  const menu = screen.getByRole('listbox')
  expect(menu.querySelectorAll('.st-swatch')).toHaveLength(9)
  expect(within(menu).getByRole('option', { name: '默认', selected: true })).toBe(document.activeElement)
  fireEvent.keyDown(menu, { key: 'Escape' })
  expect(screen.queryByRole('listbox')).toBeNull()
  choose('黄色')
  expect(css('accent-fill')).toBe('#F4BE23')
  expect(css('accent-control')).toBe('#F4BE23')
  expect(css('on-accent')).toBe('#312607')
  fireEvent.click(screen.getByText('PiLite Dark'))
  expect(css('accent-fill')).toBe('#F4BE23')
  choose('默认')
  expect(css('accent')).toBe('#A4C2F4')
  choose('紫色')
  expect(css('surface')).toBe('#1A1A1A')
  fireEvent.keyDown(screen.getByLabelText('强调色'), { key: 'Escape' })
  expect(css('surface')).toBe('#1A1A1A')
  await waitFor(() => expect(invoke).toHaveBeenCalledWith('save_settings', {
    settings: expect.objectContaining({ accent: 'purple', theme: '深色' }),
  }))
  fireEvent.click(screen.getByText('设置'))
  choose('自定义')
  const input = screen.getByLabelText('十六进制颜色')
  fireEvent.change(input, { target: { value: '900fee' } })
  expect(css('accent-fill')).toBe('#900FEE')
  fireEvent.change(input, { target: { value: '#xyz' } })
  expect(css('accent-fill')).toBe('#900FEE')
  fireEvent.blur(input)
  expect((input as HTMLInputElement).value).toBe('#900FEE')
  fireEvent.change(screen.getByLabelText('自定义强调色'), { target: { value: '#fff000' } })
  fireEvent.click(screen.getByLabelText('关闭设置'))
  await waitFor(() => expect(invoke).toHaveBeenCalledWith('save_settings', {
    settings: expect.objectContaining({ accent: 'custom', customAccent: '#FFF000', theme: '深色' }),
  }))
  fireEvent.click(screen.getByText('设置'))
  expect((screen.getByLabelText('十六进制颜色') as HTMLInputElement).value).toBe('#FFF000')
})

test('session search closes on outside clicks without swallowing the clicked action', async () => {
  const { App } = await import('../ui/main')
  localStorage.setItem('sessions', JSON.stringify([
    { id: 'a', root: '', title: '其他会话', created: 1, updated: 2 },
    { id: 'b', root: '', title: '目标会话', created: 1, updated: 1 },
  ]))
  render(<App initial={defaultSettings} />)
  const toggle = screen.getByLabelText('搜索会话 (Ctrl+K)')
  const input = () => screen.getByPlaceholderText('搜索会话')
  fireEvent.click(toggle)
  fireEvent.change(input(), { target: { value: '目标' } })
  fireEvent.click(input())
  expect(screen.queryByRole('button', { name: '其他会话' })).toBeNull()
  fireEvent.click(screen.getByRole('main'))
  expect(screen.queryByPlaceholderText('搜索会话')).toBeNull()
  expect(screen.getByRole('button', { name: '其他会话' })).toBeTruthy()
  fireEvent.keyDown(window, { key: 'k', ctrlKey: true })
  fireEvent.change(input(), { target: { value: '目标' } })
  const row = screen.getByRole('button', { name: '目标会话' })
  fireEvent.click(row)
  expect(row.getAttribute('aria-current')).toBe('true')
  expect(screen.queryByPlaceholderText('搜索会话')).toBeNull()
  fireEvent.click(toggle)
  fireEvent.click(toggle.querySelector('svg')!)
  expect(screen.queryByPlaceholderText('搜索会话')).toBeNull()
  fireEvent.click(toggle)
  fireEvent.click(screen.getByText('设置'))
  expect(screen.queryByPlaceholderText('搜索会话')).toBeNull()
  expect(await screen.findByRole('dialog')).toBeTruthy()
})

test('manual compaction is opt-in and saved independently of automatic compaction', async () => {
  const { App } = await import('../ui/main')
  render(<App initial={{ ...defaultSettings, autoCompaction: true }} />)
  async function openChatSettings() {
    fireEvent.click(screen.getByText('设置'))
    fireEvent.click(await screen.findByRole('button', { name: '对话' }))
    return screen.getByRole('switch', { name: '手动压缩上下文' })
  }
  const toggle = await openChatSettings()
  expect(toggle.getAttribute('aria-checked')).toBe('false')
  fireEvent.click(toggle)
  expect(invoke).toHaveBeenCalledWith('save_settings', {
    settings: expect.objectContaining({ manualCompaction: true, autoCompaction: true }),
  })
  fireEvent.click(screen.getByLabelText('关闭设置'))
  expect((await openChatSettings()).getAttribute('aria-checked')).toBe('true')
})

test('Escape in a dropdown dismisses the options without closing settings', async () => {
  const { App } = await import('../ui/main')
  render(<App initial={defaultSettings} />)
  fireEvent.click(screen.getByText('设置'))
  fireEvent.click(await screen.findByRole('tab', { name: '子代理' }))
  const limit = screen.getByRole('combobox', { name: '并发子代理数' })
  fireEvent.keyDown(limit.querySelector('option')!, { key: 'Escape' })
  expect(screen.getByRole('dialog')).toBeTruthy()
  fireEvent.keyDown(limit, { key: 'Escape' })
  expect(screen.queryByRole('dialog')).toBeNull()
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
