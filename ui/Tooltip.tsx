import { useEffect, useId, useLayoutEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import './tooltip.css'

// Icon buttons already have accessible names. Use data-tip for extra information
// (a full path, shortcut or value), without changing a control's accessible name.
const targets = '[data-tip], button[aria-label]:not([role="switch"]), [role="img"][aria-label], .cm-editor [title]'
function target(node: EventTarget | null) {
  if (!(node instanceof Element) || node.closest('[data-web-link]')) return null
  return node.closest(targets)
}

type Tip = { anchor: Element; text: string }
export function TooltipLayer() {
  const [tip, setTip] = useState<Tip>()
  useEffect(() => {
    let anchor: Element | null = null
    let timer: number | undefined
    let text = ''
    let warmUntil = 0
    const observer = new MutationObserver(refresh)
    function hide() {
      if (!anchor) return
      window.clearTimeout(timer)
      observer.disconnect()
      anchor = null
      if (text) {
        warmUntil = Date.now() + 350
        text = ''
        setTip(undefined)
      }
    }
    function refresh() {
      if (!anchor?.isConnected || anchor.closest('[hidden], dialog:not([open])') || document.hidden) return hide()
      const label = (anchor.getAttribute('data-tip') ?? anchor.getAttribute('aria-label'))?.trim()
      if (!label) return hide()
      if (text !== label) {
        text = label
        setTip({ anchor, text })
      }
    }
    function enter(next: Element | null, keyboard = false) {
      if (next === anchor) return
      hide()
      if (!next) return
      // CodeMirror creates its own native titles for fold markers and special characters.
      if (next.matches('.cm-editor [title]')) {
        next.setAttribute('data-tip', next.getAttribute('title')!)
        next.removeAttribute('title')
      }
      anchor = next
      timer = window.setTimeout(() => {
        refresh()
        // Watch only the active control and its parents. Handle progress updates,
        // tab switches and unmounts even if the pointer has not moved.
        for (let node = anchor; node; node = node.parentElement) {
          observer.observe(node, { childList: true, attributeFilter: ['data-tip', 'aria-label', 'hidden', 'open'] })
        }
      }, keyboard || Date.now() < warmUntil ? 80 : 420)
    }
    const controller = new AbortController()
    const options = { capture: true, signal: controller.signal }
    document.addEventListener('pointerover', (e) => {
      if (e.pointerType === 'touch' || e.buttons) return
      const next = target(e.target)
      if (next !== target(e.relatedTarget)) enter(next)
    }, options)
    document.addEventListener('pointerout', (e) => {
      if (anchor && target(e.relatedTarget) !== anchor) hide()
    }, options)
    document.addEventListener('focusin', (e) => {
      if (e.target instanceof Element && e.target.matches(':focus-visible')) enter(target(e.target), true)
    }, options)
    for (const event of ['focusout', 'pointerdown', 'pointercancel', 'click', 'contextmenu', 'keydown', 'visibilitychange'])
      document.addEventListener(event, hide, options)
    window.addEventListener('scroll', hide, options)
    window.addEventListener('resize', hide, options)
    window.addEventListener('blur', hide, { signal: controller.signal })
    return () => {
      controller.abort()
      observer.disconnect()
      window.clearTimeout(timer)
    }
  }, [])
  if (!tip) return null
  // A native modal dialog lives above the document, regardless of z-index.
  return createPortal(<Bubble {...tip} />, tip.anchor.closest('dialog[open]') ?? document.body)
}

function Bubble({ anchor, text }: Tip) {
  const ref = useRef<HTMLDivElement>(null)
  const id = useId()
  useLayoutEffect(() => {
    if (anchor.getAttribute('aria-label') === text) return
    const previous = anchor.getAttribute('aria-describedby')
    anchor.setAttribute('aria-describedby', previous ? `${previous} ${id}` : id)
    return () => {
      if (previous) anchor.setAttribute('aria-describedby', previous)
      else anchor.removeAttribute('aria-describedby')
    }
  }, [anchor, id, text])
  useLayoutEffect(() => {
    const el = ref.current!
    const r = anchor.getBoundingClientRect()
    const { offsetWidth: width, offsetHeight: height } = el
    const above = r.top >= height + 16 || r.top > innerHeight - r.bottom
    const clamp = (n: number, max: number) => Math.round(Math.max(8, Math.min(n, max - 8)))
    el.style.left = clamp(r.left + (r.width - width) / 2, innerWidth - width) + 'px'
    el.style.top = clamp(above ? r.top - height - 8 : r.bottom + 8, innerHeight - height) + 'px'
  }, [anchor, text])
  const shortcut = /^(.*) \(((?:(?:Ctrl|Cmd|Shift|Alt)\+|[⌘⌥⇧⌃])[^()]+)\)$/.exec(text)
  return (
    <div className="ui-tooltip" role="tooltip" id={id} ref={ref}>
      <span dir="auto">{shortcut ? shortcut[1] : text}</span>
      {shortcut && <kbd>{shortcut[2]}</kbd>}
    </div>
  )
}
