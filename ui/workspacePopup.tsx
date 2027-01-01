import { useEffect, useLayoutEffect, useRef, type ReactNode } from 'react'
import { createPortal } from 'react-dom'

export function Popup({ menu, close, children }: { menu: { x: number; y: number }; close: () => void; children: ReactNode }) {
  const panel = useRef<HTMLDivElement>(null)
  useLayoutEffect(() => {
    const node = panel.current!
    function place() {
      node.style.left = Math.max(4, Math.min(menu.x, innerWidth - node.offsetWidth - 5)) + 'px'
      node.style.top = Math.max(4, Math.min(menu.y, innerHeight - node.offsetHeight - 5)) + 'px'
    }
    place()
    node.focus()
    const observer = new ResizeObserver(place)
    observer.observe(node)
    return () => observer.disconnect()
  }, [menu])
  useEffect(() => {
    function outside(e: PointerEvent) {
      if (!panel.current?.contains(e.target as Node)) close()
    }
    window.addEventListener('pointerdown', outside, true)
    window.addEventListener('resize', close)
    return () => {
      window.removeEventListener('pointerdown', outside, true)
      window.removeEventListener('resize', close)
    }
  }, [close])
  return createPortal(
    <div
      ref={panel}
      tabIndex={-1}
      className="ws-popup"
      onKeyDown={(e) => {
        if (e.key === 'Escape') close()
        if (/^[crnd]$/i.test(e.key))
          panel.current?.querySelector<HTMLButtonElement>(`[data-key="${e.key.toLowerCase()}"]`)?.click()
      }}
    >
      {children}
    </div>,
    document.body,
  )
}
