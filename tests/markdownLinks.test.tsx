// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { invoke } from '@tauri-apps/api/core'
import { openUrl, revealItemInDir } from '@tauri-apps/plugin-opener'
import { EditorView } from '@uiw/react-codemirror'
import { parseLink, resolveLink } from '../ui/linkTarget'
import config from '../client/tauri.conf.json'
import { LinkBase } from '../ui/markdownLinks'
import { Answer } from '../ui/chatMessages'
import Workspace, { FilePane } from '../ui/Workspace'
import { useState } from 'react'

vi.mock('@tauri-apps/api/core', () => ({ invoke: vi.fn() }))
vi.mock('@tauri-apps/plugin-opener', () => ({ openUrl: vi.fn(), revealItemInDir: vi.fn() }))
vi.mock('@tauri-apps/plugin-dialog', () => ({ ask: vi.fn() }))
const root = 'D:\\project'
const open = vi.fn()
const clipboard = vi.fn()
const text = 'line1\r\nline2\r\nline3'
const tree: Record<string, string[]> = { '': ['src/', 'docs/'], src: ['a b.md'], docs: ['index.md'] }
beforeEach(() => {
  document.documentElement.lang = 'zh-CN'
  HTMLDialogElement.prototype.showModal = function () { this.open = true }
  Range.prototype.getClientRects = () => [] as unknown as DOMRectList
  Range.prototype.getBoundingClientRect = () => new DOMRect()
  vi.stubGlobal('ResizeObserver', class { observe() {} unobserve() {} disconnect() {} })
  Object.defineProperty(navigator, 'clipboard', { value: { writeText: clipboard }, configurable: true })
  vi.mocked(invoke).mockImplementation(async (_, args: any) => {
    const { op, path } = args.request
    if (op === 'list') return (tree[path] ?? []).map((entry) => ({
      path: (path ? path + '/' : '') + entry.replace(/\/$/, ''), dir: entry.endsWith('/'),
    }))
    if (op === 'read') return { text: path === 'docs/index.md' ? '[next](../src/a%20b.md#L2)' : text, size: 128 }
    if (op === 'index' || op === 'patch') return null
    throw Error(op)
  })
})
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.resetAllMocks()
  vi.unstubAllGlobals()
})
function Host({ message, initial = '' }: { message: string; initial?: string }) {
  const [path, setPath] = useState(initial)
  return <>
    <LinkBase.Provider value={{ root, document: '' }}><Answer text={message} /></LinkBase.Provider>
    <Workspace root={root} onOpen={(p) => { open(p); setPath(p) }} onMention={vi.fn()} onTerminal={vi.fn()} />
    {path && <FilePane root={root} path={path} onClose={vi.fn()} />}
  </>
}

test('package-lock.json highlights keys and values in preview and edit mode', async () => {
  vi.mocked(invoke).mockImplementation(async (_, args: any) => args.request.op === 'read'
    ? { text: '{"lockfileVersion":3}', size: 21 } : null)
  render(<FilePane root={root} path="package-lock.json" onClose={vi.fn()} />)
  const checkTokens = () => {
    const content = document.querySelector('.cm-content')!
    const key = within(content as HTMLElement).getByText('"lockfileVersion"')
    const number = within(content as HTMLElement).getByText('3')
    expect(key.className).not.toBe(number.className)
    return EditorView.findFromDOM(content)!.state.readOnly
  }
  await waitFor(() => expect(checkTokens()).toBe(true), { timeout: 5000 })
  fireEvent.click(screen.getByLabelText('编辑'))
  await waitFor(() => expect(checkTokens()).toBe(false))
})

test('WPF unsafe targets are rejected after decoding, including device names and alternate streams', () => {
  for (const value of [
    'javascript:alert(1)', 'javascript:123', 'C:123', 'data:text/html,foo', 'ftp://example.org', 'file://server/a', '\\\\server\\share',
    '\\\\?\\D:\\a', 'D:relative', 'dir/file:stream', 'dir/NUL.txt', '%5c%5chost/file',
    'https://trusted.com@other.com/', 'https://u:p@example.org/', 'http://@example.org/',
    '//server/a', 'a/COM¹.txt', 'dir/aux .txt', '%00.txt', 'dir/%0a.txt', 'dir/CONOUT$', 'a/.git/config',
    'bad%ZZ.md', 'file:////host/path', 'C:/x.exe%3Astream', 'x'.repeat(8193),
  ]) expect(parseLink(value), value).toBeUndefined()
})

test('line and column, relative paths, project boundary, inline vs explicit', () => {
  expect(parseLink('file:///D:/a%20b/Test.cs:21:3')).toEqual({ path: 'D:/a b/Test.cs', line: 21, column: 3 })
  expect(parseLink('src/A.cs#L12C5')).toMatchObject({ line: 12, column: 5 })
  expect(parseLink('src/A.cs#L12-L15')).toMatchObject({ line: 12, column: 0 })
  expect(parseLink('src/A.cs:2:3', true)).toBeTruthy()
  expect(parseLink('System.String', true)).toBeUndefined()
  expect(parseLink('git show src/A.cs', true)).toBeUndefined()
  expect(parseLink('docs/a b.md', true)).toBeUndefined()
  expect(parseLink('docs/a b.md')).toBeTruthy()
  expect(resolveLink(root, 'docs/page.md', './notes/a.md')?.relative).toBe('docs/notes/a.md')
  expect(resolveLink(root, '', 'd:/PROJECT/src/a.md')?.relative).toBe('src/a.md')
  expect(resolveLink(root, '', '../project2/file')?.relative).toBeUndefined()
  expect(resolveLink(root, '', 'D:/project/../../outside')?.relative).toBeUndefined()
})

test('main window grants the native open_url command only for web links', () => {
  const main = config.app.security.capabilities.find((cap) => cap.windows.includes('main'))!
  expect(main.permissions).toContainEqual({
    identifier: 'opener:allow-open-url',
    allow: [{ url: 'https://*' }, { url: 'http://*' }],
  })
})

test('HTTP(S) uses the opener, no image requests or nested links, unsafe targets inert', async () => {
  render(<Answer text={'[**safe**](https://example.com/a#L12) [bad](javascript:alert(1)) [no](https://a@b.com) ![image](https://example.com/x) [ `x.md` ](a.md) `System.String`'} />)
  expect(await screen.findAllByRole('link')).toHaveLength(2)
  expect(screen.queryByRole('img')).toBeNull()
  expect(invoke).not.toHaveBeenCalled()
  fireEvent.click(screen.getByText('safe'))
  await waitFor(() => expect(openUrl).toHaveBeenCalledWith('https://example.com/a#L12'))
  expect(invoke).not.toHaveBeenCalled()
})

test('Markdown file previews resolve local images relative to the document and preserve linked SVG badges', async () => {
  const text = [
    '[![官网](../assets/website.svg)](https://example.org/)',
    '![设置](../assets/设置%20页.PNG?v=1#example "PiLite")',
    '![again][shot]',
    '[shot]: ../assets/设置%20页.PNG',
  ].join('\n\n')
  const png = 'data:image/png;base64,AQ=='
  const svg = '<svg xmlns="http://www.w3.org/2000/svg"><text>官网</text></svg>'
  const reads: string[] = []
  vi.stubGlobal('Image', class {
    onload!: () => void
    set src(_: string) { this.onload() }
  })
  vi.mocked(invoke).mockImplementation(async (_, args: any) => {
    const { op, path } = args.request
    if (op !== 'read') return null
    if (path === 'docs/index.md') return { text, size: text.length }
    reads.push(path)
    return path.endsWith('.svg') ? { text: svg } : { image: png }
  })
  render(<FilePane root={root} path={root + '\\docs\\index.md'} onClose={vi.fn()} />)
  const badge = await screen.findByRole('img', { name: '官网' })
  expect(badge.getAttribute('src')).toBe('data:image/svg+xml;charset=utf-8,' + encodeURIComponent(svg))
  expect(document.querySelector('.ws-article svg')).toBeNull()
  expect(screen.getByAltText('设置').getAttribute('src')).toBe(png)
  expect(screen.getByAltText('设置').dataset.tip).toBe('PiLite')
  expect(screen.getByAltText('again').getAttribute('src')).toBe(png)
  expect(reads).toEqual(['assets/website.svg', 'assets/设置 页.PNG'])
  fireEvent.click(badge)
  await waitFor(() => expect(openUrl).toHaveBeenCalledWith('https://example.org/'))
  fireEvent.click(screen.getByRole('button', { name: '源码' }))
  expect(screen.queryByRole('img')).toBeNull()
})

test('image previews never fetch remote or out-of-project paths and fall back to alt text on errors', async () => {
  const text = [
    '![remote](https://example.org/x.png)', '![unc](//server/x.png)', '![outside](%2E%2E/secret.png)',
    '![scheme](file:///D:/other/a.jpg)', '![text](settings.json)', '![data](data:image/png;base64,AAAA)',
    '![missing](no.png)', '![large](big.jpg)', '![broken](bad.gif)',
  ].join('\n\n')
  const reads: string[] = []
  vi.stubGlobal('Image', class {
    naturalWidth = 8000
    naturalHeight = 5000
    onload!: () => void
    onerror!: () => void
    set src(value: string) { value.includes('gif') ? this.onerror() : this.onload() }
  })
  vi.mocked(invoke).mockImplementation(async (_, args: any) => {
    const { op, path } = args.request
    if (op !== 'read') return null
    if (path === 'README.md') return { text, size: text.length }
    reads.push(path)
    if (path === 'no.png') throw Error('missing')
    return { image: `data:image/${path === 'bad.gif' ? 'gif' : 'jpeg'};base64,AAAA` }
  })
  render(<>
    <FilePane root={root} path="README.md" onClose={vi.fn()} />
    <LinkBase.Provider value={{ root, document: '' }}><Answer text="![chat](assets/local.png)" /></LinkBase.Provider>
  </>)
  await waitFor(() => expect(reads).toEqual(['no.png', 'big.jpg', 'bad.gif']))
  for (const alt of ['remote', 'unc', 'outside', 'scheme', 'text', 'data', 'missing', 'large', 'broken', 'chat'])
    expect(screen.getByText(alt)).toBeTruthy()
  expect(screen.queryByRole('img')).toBeNull()
  expect(openUrl).not.toHaveBeenCalled()
})

test('deliberate hover shows a navigable card, not a title tooltip; moving to Open keeps it alive', async () => {
  const url = 'https://github.com/demo/test/blob/main/docs.md#L2'
  vi.mocked(invoke).mockResolvedValue({ title: 'Preview title', description: 'Preview text', image: 'data:image/png;base64,AAAA' })
  render(<Answer text={`[docs](${url})`} />)
  const link = await screen.findByRole('link')
  vi.useFakeTimers()
  expect(link.hasAttribute('title')).toBe(false)
  fireEvent.mouseEnter(link)
  await act(() => vi.advanceTimersByTimeAsync(150))
  fireEvent.mouseLeave(link)
  await act(() => vi.advanceTimersByTimeAsync(500))
  expect(invoke).not.toHaveBeenCalled()
  fireEvent.mouseEnter(link)
  await act(() => vi.advanceTimersByTimeAsync(400))
  expect(invoke).toHaveBeenCalledWith('link_preview', { url: url.split('#')[0] })
  const card = screen.getByRole('dialog', { name: '链接预览' })
  expect(card.textContent).toContain('github.com')
  expect(screen.getByText('Preview title')).toBeTruthy()
  expect(screen.getByText('Preview text')).toBeTruthy()
  expect(card.querySelector('img')?.src).toBe('data:image/png;base64,AAAA')
  fireEvent.mouseLeave(link)
  fireEvent.mouseEnter(card)
  await act(() => vi.advanceTimersByTimeAsync(300))
  await act(async () => fireEvent.click(screen.getByText('打开')))
  expect(openUrl).toHaveBeenCalledWith(url)
  expect(screen.queryByRole('dialog')).toBeNull()
  fireEvent.focus(link)
  await act(() => vi.advanceTimersByTimeAsync(400))
  expect(screen.getByText('Preview title')).toBeTruthy()
  expect(invoke).toHaveBeenCalledTimes(1)
  fireEvent.keyDown(window, { key: 'Escape' })
  expect(screen.queryByRole('dialog')).toBeNull()
})

test('queries do not leave the app on hover, and an offline preview still has a working opener', async () => {
  vi.mocked(invoke).mockRejectedValue(Error('offline'))
  render(<Answer text={'[token](https://example.org/download?key=sample) [site](https://example.org/offline)'} />)
  const token = await screen.findByText('token')
  vi.useFakeTimers()
  fireEvent.mouseEnter(token)
  await act(() => vi.advanceTimersByTimeAsync(400))
  expect(screen.getByRole('dialog').textContent).toContain('example.org')
  expect(invoke).not.toHaveBeenCalled()
  fireEvent.pointerDown(document.body)
  expect(screen.queryByRole('dialog')).toBeNull()
  fireEvent.mouseEnter(screen.getByText('site'))
  await act(() => vi.advanceTimersByTimeAsync(400))
  expect(screen.getByRole('dialog').textContent).toContain('https://example.org/offline')
  await act(async () => fireEvent.click(screen.getByText('打开')))
  expect(openUrl).toHaveBeenCalledWith('https://example.org/offline')
})

test('directory opens in tree; chat and document links reuse source and move the actual read-only editor', async () => {
  render(<Host initial={root + '\\docs\\index.md'} message={'[dir](src/) `src/a%20b.md:3:2` [space](<src/a b.md#L1>)'} />)
  fireEvent.click(await screen.findByText('dir'))
  await screen.findByText('a b.md', {}, { timeout: 5000 })
  expect(open).not.toHaveBeenCalled()
  fireEvent.click(await screen.findByRole('link', { name: 'next' }))
  const editor = () => EditorView.findFromDOM(document.querySelector('.cm-content')!)!
  await waitFor(() => expect(open).toHaveBeenCalledWith(root + '\\src\\a b.md'))
  await waitFor(() => expect(editor().state.selection.main.head).toBe(6))
  const first = editor()
  expect(first.state.readOnly).toBe(true)
  fireEvent.click(screen.getByText('src/a%20b.md:3:2'))
  await waitFor(() => expect(first.state.selection.main.head).toBe(13))
  fireEvent.click(screen.getByText('space'))
  await waitFor(() => expect(first.state.selection.main.head).toBe(0))
  expect(document.querySelector('.ws-row.selected')?.getAttribute('data-tip')).toBe('src/a b.md')
})

test('right-click copies clean paths, reveal first checks existence; cancellation and missing files cannot open', async () => {
  render(<LinkBase.Provider value={{ root, document: '' }}>
    <Answer text={'[ok](src/a%20b.md#L3) [missing](src/not.md) [out](%2E%2E/secret.txt)'} />
  </LinkBase.Provider>)
  fireEvent.click(await screen.findByText('out'))
  await screen.findByRole('dialog')
  fireEvent.click(screen.getByText('取消'))
  expect(screen.queryByRole('dialog')).toBeNull()
  expect(invoke).not.toHaveBeenCalled()
  fireEvent.contextMenu(screen.getByText('ok'))
  fireEvent.click(screen.getByText('复制相对路径'))
  await waitFor(() => expect(clipboard).toHaveBeenCalledWith('src/a b.md'))
  fireEvent.contextMenu(screen.getByText('missing'))
  fireEvent.click(screen.getByText('在资源管理器中显示'))
  await screen.findByRole('alert')
  expect(revealItemInDir).not.toHaveBeenCalled()
  fireEvent.contextMenu(screen.getByText('ok'))
  fireEvent.click(screen.getByText('在资源管理器中显示'))
  await waitFor(() => expect(revealItemInDir).toHaveBeenCalledWith(root + '\\src\\a b.md'))
  expect(openUrl).not.toHaveBeenCalled()
})

test('outside preview reads only an explicitly selected matching file and cannot save', async () => {
  render(<LinkBase.Provider value={{ root, document: '' }}>
    <Answer text={'[out](../secret.txt:3:2)'} />
  </LinkBase.Provider>)
  fireEvent.click(await screen.findByText('out'))
  const dialog = await screen.findByRole('dialog')
  const input = dialog.querySelector('input')!
  const arrayBuffer = vi.fn(async () => new TextEncoder().encode(text).buffer)
  const select = (name: string) => fireEvent.change(input, { target: { files: [{ name, size: 123, arrayBuffer }] } })
  select('other.txt')
  await screen.findByRole('alert')
  expect(arrayBuffer).not.toHaveBeenCalled()
  select('secret.txt')
  await waitFor(() => expect(dialog.querySelector('.cm-content')).toBeTruthy())
  const editor = EditorView.findFromDOM(dialog.querySelector('.cm-content')!)!
  expect(editor.state.readOnly).toBe(true)
  expect(editor.state.selection.main.head).toBe(13)
  fireEvent.click(screen.getByText('关闭'))
  expect(invoke).not.toHaveBeenCalled()
  expect(openUrl).not.toHaveBeenCalled()
  expect(revealItemInDir).not.toHaveBeenCalled()
})
