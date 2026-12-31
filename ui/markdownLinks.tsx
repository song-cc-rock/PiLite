import { createContext, useContext, useRef, useState, type ReactNode } from 'react'
import { openUrl, revealItemInDir } from '@tauri-apps/plugin-opener'
import { LinkPreview } from './linkPreview'
import { WebLink } from './webLink'
import { t } from './i18n'
import { absolute, parent, request } from './workspaceShared'
import { Popup } from './workspacePopup'
import { parseLink, resolveLink, type Position } from './linkTarget'

export const LinkBase = createContext({ root: '', document: '' })
const InsideLink = createContext(false)
type Entry = { path: string; dir: boolean; ignored?: boolean }
export type LocationEvent = CustomEvent<Entry & Position & { root: string }>

// Only the custom renderer receives raw destinations, including Windows drive letters.
export const linkTransform = (url: string, key: string) => key === 'href' ? url : ''
export const linkComponents = {
  img: ({ alt }: { alt?: string }) => <>{alt}</>,
  a: ({ href, children }: { href?: string; children?: ReactNode }) => (
    <InsideLink.Provider value={true}>
      <MarkdownLink key={href} raw={href ?? ''}>{children}</MarkdownLink>
    </InsideLink.Provider>
  ),
  code: function Inline({ children, className }: { children?: ReactNode; className?: string }) {
    const body = <code className={className}>{children}</code>
    return useContext(InsideLink) || typeof children !== 'string' || children.includes('\n')
      ? body
      : <MarkdownLink key={children} raw={children} inline>{body}</MarkdownLink>
  },
}

function MarkdownLink({ raw, inline, children }: { raw: string; inline?: boolean; children: ReactNode }) {
  const { root, document } = useContext(LinkBase)
  const anchor = useRef<HTMLAnchorElement>(null)
  const [menu, setMenu] = useState<{ x: number; y: number }>()
  const [external, setExternal] = useState(false)
  const [error, setError] = useState('')
  const target = parseLink(raw, inline)
  if (!target) return inline ? children : <span data-tip={t('无法打开链接')}>{children} ⚠</span>
  const url = 'url' in target ? target.url : undefined
  const file = 'path' in target ? resolveLink(root, document, target.path) : undefined
  const current = () => anchor.current?.isConnected && !anchor.current.closest('[hidden]')
  async function follow(reveal = false) {
    if (!current()) return
    if (url) return openUrl(url)
    if (!file || !target || !('path' in target)) throw t('请重新选择项目文件夹')
    const path = file.relative
    if (path === undefined) {
      if (reveal) throw t('只能操作工作区内的文件或文件夹')
      setExternal(true)
      return
    }
    const rows = await request<Entry[]>(root, {
      op: 'list', path: parent(path), query: '', ignored: null, hidden: true,
    })
    if (!current()) return
    let row = path ? rows.find((r) => r.path === path) : { path, dir: true }
    if (!row && /^[a-z]:[\\/]/i.test(root)) {
      row = rows.find((r) => r.path.toLowerCase() === path.toLowerCase())
    }
    if (!row) throw t('未找到匹配的文件')
    if (reveal) return revealItemInDir(path ? absolute(root, row.path) : root)
    const detail = { ...target, ...row, root }
    window.dispatchEvent(new CustomEvent('pilite:locate', { detail }))
  }
  function run(action: () => Promise<void>) {
    setMenu(undefined)
    setError('')
    void Promise.resolve().then(action).catch((e) => setError(String(e)))
  }
  const copy = (value: string) => run(() => navigator.clipboard.writeText(value))
  const open = () => run(() => follow())
  function context(e: React.MouseEvent) {
    e.preventDefault()
    setMenu({ x: e.clientX, y: e.clientY })
  }
  return (
    <>
      {url ? (
        <WebLink url={url} anchor={anchor} open={open} onContextMenu={context}>{children}</WebLink>
      ) : (
        <a
          ref={anchor}
          href="#"
          data-tip={file?.full ?? raw}
          onClick={(e) => {
            e.preventDefault()
            if (!e.detail || !window.getSelection()?.toString()) open()
          }}
          onContextMenu={context}
        >{children}</a>
      )}
      {error && <span role="alert" className="ws-danger"> {t('无法打开链接')} · {error}</span>}
      {external && file && 'path' in target && (
        <LinkPreview path={file.full} position={target} close={() => setExternal(false)} />
      )}
      {menu && (
        <Popup menu={menu} close={() => setMenu(undefined)}>
          <button onClick={() => run(() => follow())}>{t(url ? '在默认浏览器中打开' : '在 PiLite 中打开')}</button>
          {url && <button onClick={() => copy(url)}>{t('复制链接地址')}</button>}
          {file && (
            <>
              <button disabled={file.relative === undefined} onClick={() => run(() => follow(true))}>
                {t('在资源管理器中显示')}
              </button>
              <button onClick={() => copy(file.full)}>{t('复制绝对路径')}</button>
              {file.relative !== undefined && (
                <button onClick={() => copy(file.relative || '.')}>{t('复制相对路径')}</button>
              )}
            </>
          )}
          <button onClick={() => copy(anchor.current?.textContent ?? '')}>{t('复制链接文字')}</button>
        </Popup>
      )}
    </>
  )
}
