import type { ReactNode } from 'react'
import { SquarePen } from 'lucide-react'
import { Icon } from './Icon'
import { shortcutLabel } from './i18n'

type Props = {
  sideWidth?: number
  toggleSidebar: () => void
  title: string
  searching: boolean
  toggleSearch: () => void
  newTask: () => void
  fullscreen: boolean
  paneToggle: ReactNode
}

export function MacToolbar(p: Props) {
  const sidebar = p.sideWidth !== undefined
  return (
    <header className="mac-toolbar" data-tauri-drag-region>
      <div className="mac-leading" data-tauri-drag-region data-sidebar={sidebar} data-fullscreen={p.fullscreen} style={{ width: sidebar ? 'var(--side-width)' : undefined }}>
        <button
          aria-label={shortcutLabel('显示或隐藏侧栏 (Ctrl+B)', true)}
          aria-expanded={sidebar}
          onClick={p.toggleSidebar}
        >
          <Icon name="panel" />
        </button>
        <button
          data-session-search
          aria-expanded={p.searching}
          aria-label={shortcutLabel('搜索会话 (Ctrl+K)', true)}
          onClick={p.toggleSearch}
        >
          <Icon name="search" />
        </button>
        <button aria-label={shortcutLabel('新建任务 (Ctrl+N)', true)} onClick={p.newTask}>
          <SquarePen />
        </button>
      </div>
      <span className="mac-session" data-tip={p.title} data-tauri-drag-region>{p.title}</span>
      {p.paneToggle}
    </header>
  )
}
