import { useLayoutEffect, useState, type ReactNode } from 'react'
import { ChevronLeft, ChevronRight, SquarePen, SquareTerminal } from 'lucide-react'
import { Icon } from './Icon'
import { t } from './i18n'
import type { Session } from './types'

type Props = {
  sideWidth?: number
  toggleSidebar: () => void
  sessions: Session[]
  current: Session
  select: (session: Session) => void
  searching: boolean
  toggleSearch: () => void
  newTask: () => void
  terminalVisible: boolean
  toggleTerminal: () => void
  paneToggle: ReactNode
  children: ReactNode
}

// Track visits, not message updates. Only keep IDs so a renamed or removed chat never goes stale.
function Navigation({ sessions, current, select }: Pick<Props, 'sessions' | 'current' | 'select'>) {
  const [history, setHistory] = useState({ ids: [current.id], index: 0 })
  const { ids, index } = history
  useLayoutEffect(() => {
    if (ids[index] === current.id) return
    const next = [...ids.slice(0, index + 1), current.id].slice(-100)
    setHistory({ ids: next, index: next.length - 1 })
  }, [current.id, ids, index])
  function destination(step: number) {
    for (let i = index + step; i >= 0 && i < ids.length; i += step) {
      if (ids[i] === current.id) continue
      const session = sessions.find((s) => s.id === ids[i] && !s.archived)
      if (session) return () => {
        setHistory({ ids, index: i })
        select(session)
      }
    }
  }
  const back = destination(-1), forward = destination(1)
  return (
    <>
      <button aria-label={t('后退')} disabled={!back} onClick={back}><ChevronLeft /></button>
      <button aria-label={t('前进')} disabled={!forward} onClick={forward}><ChevronRight /></button>
    </>
  )
}

export function MacToolbar(p: Props) {
  const sidebar = p.sideWidth !== undefined
  const title = p.current.title || t('新任务')
  return (
    <header className="mac-toolbar" data-tauri-drag-region>
      <div className="mac-leading" data-tauri-drag-region data-sidebar={sidebar} style={{ width: p.sideWidth }}>
        <button
          aria-label={t('显示或隐藏侧栏 (Ctrl+B)').replace('Ctrl+', 'Cmd+')}
          aria-expanded={sidebar}
          onClick={p.toggleSidebar}
        >
          <Icon name="panel" />
        </button>
        <Navigation sessions={p.sessions} current={p.current} select={p.select} />
      </div>
      <div className="mac-context" data-tauri-drag-region>
        {p.children}
        <span className="mac-session" data-tip={title} data-tauri-drag-region>{title}</span>
      </div>
      <div className="mac-actions" data-tauri-drag-region>
        <button
          data-session-search
          aria-expanded={p.searching}
          aria-label={t('搜索会话 (Ctrl+K)').replace('Ctrl+', 'Cmd+')}
          onClick={p.toggleSearch}
        >
          <Icon name="search" />
        </button>
        <button aria-label={t('新建任务 (Ctrl+N)').replace('Ctrl+', 'Cmd+')} onClick={p.newTask}>
          <SquarePen />
        </button>
        {p.current.root && (
          <button aria-label={t('终端')} aria-pressed={p.terminalVisible} onClick={p.toggleTerminal}>
            <SquareTerminal />
          </button>
        )}
        {p.paneToggle}
      </div>
    </header>
  )
}
