// @vitest-environment jsdom
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import SettingsPanel, { defaultSettings } from '../ui/Settings'
import type { Settings } from '../ui/types'

const { invoke, ask, open } = vi.hoisted(() => ({ invoke: vi.fn(), ask: vi.fn(), open: vi.fn() }))
vi.mock('@tauri-apps/api/core', () => ({ invoke }))
vi.mock('@tauri-apps/plugin-dialog', () => ({ ask, open }))
vi.mock('@tauri-apps/plugin-opener', () => ({ openUrl: vi.fn() }))

const root = 'D:\\mock-project'
const name = '@demo/pi-test'
const source = 'npm:' + name
const plugin = {
  Name: name,
  Id: 'global',
  Version: '1.0.0',
  Root: 'mock/global',
  Description: 'Mock extension',
  Project: null,
  Enabled: true,
  Source: source,
  Author: 'demo',
  Extensions: ['index.js'],
  Skills: ['SKILL.md'],
  Prompts: [],
  Themes: [],
}
const row = { package: { name, version: '2.0.0', keywords: ['pi-package'] } }
const tasks = (name: string) => invoke.mock.calls.filter(([, p]) => p.name === name).map(([, p]) => p.args[0])
const button = (name: string | RegExp) => screen.getByRole('button', { name })
async function click(name: string | RegExp) {
  await act(async () => {
    fireEvent.click(button(name))
  })
}
const load = () =>
  act(async () => {
    await vi.advanceTimersByTimeAsync(250)
  })
function panel(settings: Settings = defaultSettings, initialTab = 'plugins') {
  const save = vi.fn()
  const view = render(
    <SettingsPanel
      settings={settings}
      initialTab={initialTab}
      root={root}
      onClose={vi.fn()}
      onSave={save}
    />,
  )
  return () => {
    fireEvent.click(button('关闭设置'))
    expect(save).toHaveBeenCalled()
    view.unmount()
    return JSON.parse(JSON.stringify(save.mock.lastCall![0])) as Settings
  }
}

beforeEach(() => {
  vi.useFakeTimers()
  document.documentElement.lang = 'zh-CN'
  ask.mockResolvedValue(true)
  invoke.mockImplementation(async (_cmd, { name: task, args: [arg] }) => {
    if (task === 'plugin_status') return '{}'
    if (task === 'registry')
      return JSON.stringify(arg.endsWith('/latest') ? { version: '2.0.0' } : { objects: [row], total: 1 })
    if (task === 'plugins')
      return JSON.stringify({ ...plugin, Id: 'new', Version: '2.0.0', Root: 'mock/new' })
    throw Error('Unexpected task: ' + task)
  })
})
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.resetAllMocks()
})

test('设置标签切换不再为说明文字插入状态栏，加载失败仍提示错误', async () => {
  invoke.mockImplementation(async (cmd) => cmd === 'activity' ? { daily: {} } : '[]')
  panel(defaultSettings, 'about')
  for (const name of ['用量', '技能', '子代理', '插件', 'MCP']) {
    await act(async () => { fireEvent.click(screen.getByRole('tab', { name })) })
    expect(screen.queryByRole('status')).toBeNull()
  }
  cleanup()
  invoke.mockRejectedValueOnce(Error('技能读取失败'))
  panel(defaultSettings, 'skills')
  await load()
  expect(screen.getByRole('status').textContent).toContain('技能读取失败')
})

test('G09: category search filters exact package tags, deduplicates pages and exposes market updates', async () => {
  panel({ ...defaultSettings, plugins: [plugin] })
  invoke.mockResolvedValueOnce(
    JSON.stringify({
      objects: [...Array(23).fill(row), { package: { name: 'bad', keywords: 'not-pi-package' } }],
      total: 25,
    }),
  )
  fireEvent.change(screen.getByPlaceholderText('搜索插件…'), { target: { value: 'a & b' } })
  await click('扩展')
  await click(/推荐/)
  await load()
  expect(tasks('registry')).toEqual([
    '-/v1/search?text=keywords%3Api-package%20extension%20a%20%26%20b&size=24&from=0&popularity=1&quality=0&maintenance=0',
  ])
  await click('加载更多')
  await load()
  expect(tasks('registry')[1]).toContain('&from=24')
  expect(screen.queryByText('bad')).toBeNull()
  expect(screen.getAllByText(name)).toHaveLength(1)
  expect(screen.getByText('1.0.0 → 2.0.0')).toBeTruthy()
  await click('更新')
  expect(tasks('plugins')).toEqual([source + '@2.0.0'])
})

test('G09: cancel, install reviewed release, disable, update without enabling, reopen and uninstall', { timeout: 15000 }, async () => {
  const close = panel()
  await load()
  ask.mockResolvedValueOnce(false)
  await click('安装')
  expect(ask.mock.calls[0][0]).toContain('安装 · 全局\n' + source + '@2.0.0')
  expect(ask.mock.calls[0][0]).toContain('扩展可执行本地代码')
  expect(tasks('plugins')).toEqual([])
  await click('安装')
  expect(tasks('plugins')).toEqual([source + '@2.0.0'])
  await click('禁用')
  const saved = close()
  expect(saved.plugins).toEqual([
    { ...plugin, Root: 'mock/new', Id: 'new', Version: '2.0.0', Enabled: false },
  ])
  const closeUpdate = panel(saved)
  await click(/^可更新/)
  invoke.mockResolvedValueOnce('{"version":"2.1.0"}')
  await load()
  expect(tasks('registry').at(-1)).toBe('%40demo%2Fpi-test/latest')
  const search = screen.getByPlaceholderText('搜索插件…')
  fireEvent.change(search, { target: { value: 'missing' } })
  await load()
  expect(screen.queryByText(name)).toBeNull()
  fireEvent.change(search, { target: { value: 'EXTENSION' } })
  await load()
  expect(tasks('registry')).toHaveLength(2) // Updates are filtered locally.
  invoke.mockResolvedValueOnce(JSON.stringify({ ...plugin, Id: 'updated', Version: '2.1.0' }))
  await click('更新')
  expect(tasks('plugins').at(-1)).toBe(source + '@2.1.0')
  const updated = closeUpdate()
  expect(updated.plugins).toEqual([{ ...plugin, Id: 'updated', Version: '2.1.0', Enabled: false }])
  const finish = panel(updated)
  await click(/^已安装/)
  await click(/pi-test/)
  expect(screen.getByText('SKILL.md')).toBeTruthy()
  ask.mockResolvedValueOnce(false)
  await click('启用')
  await click('启用')
  const enabled = finish()
  expect(enabled.plugins[0].Enabled).toBe(true)
  const remove = panel(enabled)
  await click(/^已安装/)
  await click(/pi-test/)
  expect(button('禁用')).toBeTruthy()
  ask.mockResolvedValueOnce(false)
  await click('卸载')
  await click('卸载')
  expect(remove().plugins).toEqual([])
})

test('G09: mismatched release cannot replace an installed plugin', async () => {
  const close = panel({ ...defaultSettings, plugins: [plugin] })
  await load()
  invoke.mockResolvedValueOnce(JSON.stringify({ ...plugin, Version: '3.0.0' }))
  await click('更新')
  expect(screen.getByText(/插件名称或版本不匹配/)).toBeTruthy()
  await click('禁用')
  expect(close().plugins).toEqual([{ ...plugin, Enabled: false }])
})

test('G09: manual scoped pin survives reopening, skips latest and leaves global copy intact', async () => {
  const close = panel({ ...defaultSettings, plugins: [plugin] })
  await click('项目')
  await click('手动安装')
  fireEvent.change(screen.getByRole('textbox'), { target: { value: source + '@2.0.0' } })
  await click('安装')
  expect(ask.mock.calls[0][0]).toContain(`安装 · 项目\n${source}@2.0.0\n${root}`)
  const saved = close()
  expect(saved.plugins).toEqual([
    plugin,
    { ...plugin, Id: 'new', Root: 'mock/new', Project: root, Source: source + '@2.0.0', Version: '2.0.0' },
  ])
  const finish = panel(saved)
  await click('项目')
  await click(/^可更新/)
  await load()
  expect(tasks('registry')).toEqual([])
  await click(/^已安装/)
  await click(/pi-test/)
  await click('卸载')
  expect(finish().plugins).toEqual([plugin])
})

test('G08: skill discovery receives plugin scope; individual and group switches survive reopening', async () => {
  const skills = ['one', 'two'].map((name) => ({
    name,
    description: name,
    body: 'body',
    scope: '项目',
    file: name + '.md',
  }))
  invoke.mockResolvedValue(JSON.stringify(skills))
  const close = panel({ ...defaultSettings, plugins: [plugin] }, 'skills')
  await load()
  expect(invoke).toHaveBeenCalledWith('runtime_task', {
    name: 'skills',
    args: [root],
    options: {
      plugins: [{ Id: 'global', Project: null, Enabled: true }],
      skills: { added: [] },
    },
  })
  const toggle = (name: string) => fireEvent.click(screen.getByRole('switch', { name }))
  toggle('one')
  expect(screen.getByText('1/2')).toBeTruthy()
  toggle('项目技能')
  const saved = close()
  expect(saved.skills.disabled).toEqual(['one.md', 'two.md'])
  const finish = panel(saved, 'skills')
  await load()
  expect(screen.getByText('0/2')).toBeTruthy()
  toggle('项目技能')
  expect(finish().skills.disabled).toEqual([])
})

test('G08: manually added skill is rediscovered and re-enabled without losing other exclusions', async () => {
  const file = 'D:\\mock\\SKILL.md'
  invoke.mockImplementation(async (_cmd, { options }) =>
    JSON.stringify(
      options.skills.added.map((path: string) => ({
        name: 'extra',
        file: path,
        description: 'manual test',
        scope: '全局',
        body: 'manual body',
      })),
    ),
  )
  const close = panel(
    { ...defaultSettings, skills: { added: [], disabled: [file.toLowerCase(), 'other.md'] } },
    'skills',
  )
  await load()
  open.mockResolvedValue(file)
  await click(/添加技能/)
  expect(screen.getByText('manual body')).toBeTruthy()
  expect(screen.getByRole('switch', { name: 'extra' }).getAttribute('aria-checked')).toBe('true')
  expect(close().skills).toEqual({ added: [file], disabled: ['other.md'] })
})
