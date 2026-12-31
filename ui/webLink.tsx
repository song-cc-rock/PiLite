import { useEffect, useRef, useState, type MouseEventHandler, type ReactNode, type RefObject } from 'react'
import { createPortal } from 'react-dom'
import { invoke } from '@tauri-apps/api/core'
import { ExternalLink, Github, Globe } from 'lucide-react'
import { t } from './i18n'
import './webLink.css'

type Preview = { title?: string; description?: string; image?: string }
// In-memory only. Share in-flight previews, including repeated links in a reply.
const previews = new Map<string, { until: number; data: Promise<Preview> }>()
function load(url: URL): Promise<Preview> {
  // A hover must not send query parameters (including tokens) or fragments.
  if (url.search || url.port || !url.hostname.includes('.')) return Promise.resolve({})
  const key = url.origin + url.pathname
  const cached = previews.get(key)
  if (cached && cached.until > Date.now()) return cached.data
  if (previews.size >= 16) previews.delete(previews.keys().next().value!)
  const data = invoke<Preview>('link_preview', { url: key }).catch(() => ({}))
  previews.set(key, { until: Date.now() + 300_000, data })
  return data
}

function Summary({ url, label }: { url: URL; label: string }) {
  const [preview, set] = useState<Preview>()
  useEffect(() => {
    let live = true
    void load(url).then((info) => { if (live) set(info ?? {}) })
    return () => { live = false }
  }, [url.href])
  const image = preview?.image
  return (
    <div className="web-summary" aria-busy={!preview}>
      {image && /^data:image\/(png|jpeg|webp);base64,/.test(image) && (
        <img alt="" src={image} onError={(e) => { e.currentTarget.hidden = true }} />
      )}
      <div>
        <strong>{preview?.title || label || url.host}</strong>
        <p>{!preview ? t('正在读取…') : preview.description || url.href}</p>
      </div>
    </div>
  )
}

export function WebLink({ url, anchor, children, open, onContextMenu }: {
  url: string
  anchor: RefObject<HTMLAnchorElement | null>
  children: ReactNode
  open: () => void
  onContextMenu: MouseEventHandler<HTMLAnchorElement>
}) {
  const panel = useRef<HTMLDivElement>(null)
  const timer = useRef<number>(undefined)
  const [rect, show] = useState<DOMRect>()
  const cancel = () => window.clearTimeout(timer.current)
  function hide() {
    cancel()
    show(undefined)
  }
  function enter() {
    cancel()
    if (rect) return
    timer.current = window.setTimeout(() => {
      const link = anchor.current
      if (link?.isConnected && !link.closest('[hidden]') && !document.hidden) show(link.getBoundingClientRect())
    }, 400)
  }
  function leave() {
    cancel()
    if (rect) timer.current = window.setTimeout(hide, 200)
  }
  useEffect(() => cancel, [])
  useEffect(() => {
    if (!rect) return
    function outside(e: Event) {
      if (e.target instanceof Node && panel.current?.contains(e.target)) return
      hide()
    }
    function key(e: KeyboardEvent) {
      if (e.key !== 'Escape') return
      e.stopPropagation()
      if (panel.current?.contains(document.activeElement)) anchor.current?.focus({ preventScroll: true })
      hide()
    }
    window.addEventListener('keydown', key, true)
    window.addEventListener('pointerdown', outside, true)
    window.addEventListener('scroll', outside, true)
    window.addEventListener('resize', hide)
    window.addEventListener('blur', hide)
    return () => {
      window.removeEventListener('keydown', key, true)
      window.removeEventListener('pointerdown', outside, true)
      window.removeEventListener('scroll', outside, true)
      window.removeEventListener('resize', hide)
      window.removeEventListener('blur', hide)
    }
  }, [rect])
  const target = rect && new URL(url)
  const above = rect && (rect.top >= 356 || rect.top > innerHeight - rect.bottom)
  return (
    <>
      <a
        href="#"
        data-web-link
        ref={anchor}
        onMouseEnter={enter}
        onMouseLeave={leave}
        onFocus={enter}
        onBlur={leave}
        onKeyDown={(e) => {
          if (e.key === 'ArrowDown' && panel.current) {
            e.preventDefault()
            panel.current.querySelector('button')?.focus()
          }
        }}
        onClick={(e) => {
          e.preventDefault()
          hide()
          if (!e.detail || !window.getSelection()?.toString()) open()
        }}
        onContextMenu={(e) => { hide(); onContextMenu(e) }}
      >{children}</a>
      {rect && target && createPortal(
        <div
          ref={panel} className="web-card" role="dialog" aria-label={t('链接预览')}
          onMouseEnter={cancel} onMouseLeave={leave} onFocus={cancel} onBlur={leave}
          style={{
            left: Math.max(10, Math.min(rect.left, innerWidth - 370)),
            maxHeight: Math.max(0, (above ? rect.top : innerHeight - rect.bottom) - 18),
            ...(above ? { bottom: innerHeight - rect.top + 8 } : { top: rect.bottom + 8 }),
          }}
        >
          <header>
            {target.hostname === 'github.com' ? <Github size={14} /> : <Globe size={14} />}
            <span dir="ltr">{target.host}</span>
            <button type="button" onClick={() => { hide(); open() }}>
              {t('打开')} <ExternalLink size={14} />
            </button>
          </header>
          <Summary url={target} label={anchor.current?.textContent || ''} />
        </div>, document.body,
      )}
    </>
  )
}
