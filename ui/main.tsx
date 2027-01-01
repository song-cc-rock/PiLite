import { lazy, Suspense, useEffect, useLayoutEffect, useRef, useState, type CSSProperties, type PointerEvent } from 'react'
import { createRoot } from 'react-dom/client'
import { getCurrentWindow } from '@tauri-apps/api/window'
import { invoke, isTauri } from '@tauri-apps/api/core'
import { listen } from '@tauri-apps/api/event'
import { ask } from '@tauri-apps/plugin-dialog'
import { Minus, Square, Copy, X } from 'lucide-react'
import './shell.css'
import { apply } from './theme'
import { shortcutLabel, t } from './i18n'
import { Icon } from './Icon'
import type { Session, Settings } from './types'
import { MacToolbar } from './MacToolbar'
import { ProjectPicker, type ProjectPickerProps } from './ProjectPicker'
import Sidebar, { type Project, insert, projectName } from './Sidebar'
import Workspace, { WorkspaceActions, FilePane } from './Workspace'
import Chat from './Chat'
import { defaultSettings } from './defaultSettings'
import { cachedModelName, preferredModel, rememberModelName } from './modelPreferences'
import { kind, notify } from './workspaceShared'
import { hasFileDraft, hasPendingFiles } from './workspaceDocument'
import { exitGuard } from './exitGuard'
import { isPermissionGranted, requestPermission, sendNotification } from '@tauri-apps/plugin-notification'
import logo from '../assets/Pi.svg'
import { version } from '../package.json'
import { UpdateButton } from './UpdateButton'
import { TooltipLayer } from './Tooltip'
import { dependencies as runtimeDependencies } from '../agent/package.json'

const Terminal = lazy(() => import('./Terminal'))
const SettingsPanel = lazy(() => import('./Settings'))
// NUL cannot occur in a real file path.
const terminalPrefix = '\0terminal:'
const isTerminal = (file: string) => file.startsWith(terminalPrefix)
type Dock = {
  path: string
  tabs: string[]
  confirm?: boolean
  mode: 'split' | 'expanded' | 'hidden'
}
const emptyDock: Dock = { path: '', tabs: [], mode: 'split' }
const defaultFilesHeight = 300
function revealTab(el: HTMLDivElement | null) {
  el?.scrollIntoView?.({ block: 'nearest', inline: 'nearest' })
}
const native = isTauri() ? getCurrentWindow() : undefined
async function alertUser(settings: Settings, title: string, kind: 'notifyComplete' | 'notifyInput') {
  if (!native || !settings.notifications || !settings[kind] || (await native.isFocused())) return
  if ((await isPermissionGranted()) || (await requestPermission()) === 'granted')
    sendNotification({
      title: 'PiLite · ' + t(kind === 'notifyComplete' ? '任务完成' : '需要输入'),
      body: title,
    })
}
function flags(event: string, key: string) {
  const [ids, update] = useState(new Set<string>())
  useLayoutEffect(() => {
    function listener(e: Event) {
      const detail = (e as CustomEvent).detail
      update((old) => {
        const id = detail.id
        if (old.has(id) === !!detail[key]) return old
        const next = new Set(old)
        if (detail[key]) next.add(id)
        else next.delete(id)
        return next
      })
    }
    window.addEventListener(event, listener)
    return () => window.removeEventListener(event, listener)
  }, [event, key])
  return ids
}
const fresh = (root = ''): Session => ({
  id: crypto.randomUUID(),
  root,
  title: t('新任务'),
  created: Date.now(),
  updated: Date.now(),
})
function stored<T>(key: string, initial: T) {
  const [value, set] = useState<T>(() => {
    try {
      return JSON.parse(localStorage.getItem(key) ?? 'null') ?? initial
    } catch {
      return initial
    }
  })
  useEffect(() => {
    localStorage.setItem(key, JSON.stringify(value))
  }, [value, key])
  return [value, set] as const
}
function Divider({
  variable,
  value,
  reset,
  clamp,
  onChange,
}: {
  variable: '--files-height' | '--side-width' | '--file-width'
  value: number
  reset: number
  clamp: (n: number) => number
  onChange: (n: number) => void
}) {
  const row = variable === '--files-height'
  const sign = variable === '--side-width' ? 1 : -1
  function start(e: PointerEvent<HTMLDivElement>) {
    if (e.button !== 0 || !e.isPrimary) return
    const target = e.currentTarget, shell = target.closest<HTMLElement>('.shell')!
    const at = row ? e.clientY : e.clientX
    let next = value, frame = 0
    target.setPointerCapture(e.pointerId)
    // Preview in CSS at most once per frame. Only persist/reconcile the full
    // session list, workspace and editor when the drag actually finishes.
    target.onpointermove = (m) => {
      next = clamp(value + sign * ((row ? m.clientY : m.clientX) - at))
      if (!frame) frame = requestAnimationFrame(() => {
        frame = 0
        shell.style.setProperty(variable, `${next}px`)
      })
    }
    target.onlostpointercapture = () => {
      target.onpointermove = target.onlostpointercapture = null
      cancelAnimationFrame(frame)
      shell.style.setProperty(variable, `${next}px`)
      onChange(next)
    }
  }
  return (
    <div
      tabIndex={0}
      role="separator"
      aria-orientation={row ? 'horizontal' : 'vertical'}
      aria-valuenow={value}
      className={`divider ${row ? 'horizontal' : 'vertical'}`}
      onDoubleClick={() => onChange(clamp(reset))}
      onPointerDown={start}
      onKeyDown={(e) => {
        if (e.key === 'Enter' || e.key === 'Home' || e.key === 'End') {
          e.preventDefault()
          onChange(clamp(e.key === 'Enter' ? reset : e.key === 'Home' ? 0 : Number.MAX_SAFE_INTEGER))
          return
        }
        const direction = (row ? ['ArrowUp', 'ArrowDown'] : ['ArrowLeft', 'ArrowRight']).indexOf(e.key)
        if (direction !== -1) {
          e.preventDefault()
          onChange(clamp(value + (direction ? 1 : -1) * sign * (e.shiftKey ? 32 : 12)))
        }
      }}
    />
  )
}
function Welcome({ branch, ...picker }: ProjectPickerProps & { branch: string }) {
  return (
    <div className="welcome">
      <div>
        <img width={40} height={40} src={logo} />
        <div>
          PiLite
          <small>
            v{version}　·　pi v{runtimeDependencies['@earendil-works/pi-coding-agent']}
          </small>
        </div>
      </div>
      <ProjectPicker {...picker} />
      {branch && (
        <button
          className="pill"
          style={{ marginLeft: 6 }}
          onClick={(e) => {
            const r = e.currentTarget.getBoundingClientRect()
            notify(picker.root, { action: 'branches', x: r.left, y: r.bottom })
          }}
        >
          <Icon name="branch" size={12} />
          {branch}
          <Icon name="chevDown" size={10} />
        </button>
      )}
    </div>
  )
}
export function App({ initial, systemControls = false }: { initial: Settings; systemControls?: boolean }) {
  const [s, set] = useState(initial),
    [tab, settings] = useState<string>()
  const drafts = flags('pilite:draft', 'draft'),
    pending = flags('pilite:pending', 'pending'),
    connecting = flags('pilite:connecting', 'connecting')
  const [projects, setProjects] = stored<Project[]>('projects', []),
    [sessions, setSessions] = stored<Session[]>('sessions', [])
  const [draft, setDraft] = useState(() => fresh()),
    [id, active] = useState(draft.id),
    [busy, mark] = useState(new Set<string>())
  const current = sessions.find((x) => x.id === id) ?? draft,
    root = current.root
  const [branch, setBranch] = useState('')
  const [visible, side] = stored('sidebar', true),
    [sideWidth, width] = stored('sideWidth', 286),
    [fileWidth, resize] = stored('fileWidth', 480),
    [filesHeight, height] = stored('filesHeight', defaultFilesHeight)
  const [tree, expand] = stored('tree', true),
    [files, showFiles] = useState(false)
  const [documents, storeDocs] = useState(new Map<string, Dock>())
  const { path, tabs, confirm, mode } = documents.get(root) ?? emptyDock
  const terminal = isTerminal(path), expanded = mode === 'expanded', collapsed = mode === 'hidden'
  function updateDock(patch: Partial<Dock>) {
    storeDocs((old) => {
      const dock = { ...(old.get(root) ?? emptyDock), ...patch }
      const next = new Map(old)
      if (dock.path) next.set(root, dock)
      else next.delete(root)
      return next
    })
  }
  function open(file: string, confirm = false) {
    // A branch switch closes files, not live shells.
    const next = file ? [...new Set([...tabs, file])] : tabs.filter(isTerminal)
    updateDock({ path: file || next[0] || '', tabs: next, confirm, mode: file && collapsed ? 'split' : mode })
  }
  function addTerminal() {
    const last = Math.max(0, ...tabs.filter(isTerminal).map((id) => Number(id.slice(terminalPrefix.length))))
    open(terminalPrefix + (last + 1))
  }
  function showTerminal() {
    const existing = tabs.find(isTerminal)
    if (!existing) addTerminal()
    else if (!terminal) open(existing)
    else if (collapsed) updateDock({ mode: 'split' })
  }
  function closeFile(file: string) {
    if (file !== path && !isTerminal(file) && hasFileDraft(root, file)) return open(file, true)
    const next = tabs.filter((x) => x !== file)
    const selected = file === path ? next[Math.min(tabs.indexOf(file), next.length - 1)] || '' : path
    updateDock({ path: selected, tabs: next, confirm: false })
  }
  const paneToggle = (
    <button
      className="pane-toggle"
      aria-label={t('切换文件面板')}
      aria-expanded={!collapsed}
      onClick={() => updateDock({ mode: collapsed ? 'split' : 'hidden' })}
    >
      <Icon name="panelRight" />
    </button>
  )
  function renderTabs(close: () => void, dirty = false, saving = false) {
    const list = (
      <div className="file-tabs" data-tauri-drag-region={systemControls || undefined}>
        {tabs.map((file) => {
          const active = file === path
          const shell = isTerminal(file)
          const number = shell ? file.slice(terminalPrefix.length) : ''
          const label = shell ? t('终端') + (number === '1' ? '' : ` ${number}`) : file.split(/[\\/]/).at(-1)
          const modified = active ? dirty : !shell && hasFileDraft(root, file)
          return (
            <div className="file-tab" key={file} data-active={active} ref={active ? revealTab : undefined}>
              <button data-tip={shell ? root : file} aria-pressed={active} onClick={() => open(file)}>
                <Icon name={shell ? 'terminal' : kind(file)} />
                <span>{label}</span>
                {modified && <b data-tip={t('有未保存的修改')}>●</b>}
              </button>
              <button
                className="tab-close"
                aria-label={`${t('关闭')} ${label}`}
                disabled={active && saving}
                onClick={active ? close : () => closeFile(file)}
              >
                <Icon name="close" size={12} />
              </button>
            </div>
          )
        })}
      </div>
    )
    return (
      <div className="file-bar" data-tauri-drag-region={systemControls || undefined}>
        {list}
        <button
          aria-label={t('切换放大')}
          aria-pressed={expanded}
          onClick={() => updateDock({ mode: expanded ? 'split' : 'expanded' })}
        >
          <Icon name={expanded ? 'compress' : 'expand'} />
        </button>
        {!collapsed && paneToggle}
      </div>
    )
  }
  const [filter, search] = useState<string>(),
    [message, notice] = useState(''),
    [maximized, max] = useState(false),
    [fullscreen, setFullscreen] = useState(false)
  const report = (e: unknown) => notice(String(e))
  function toggleSidebar() {
    if (expanded) updateDock({ mode: 'split' })
    if (visible && !expanded) search(undefined)
    side(expanded || !visible)
  }
  function openSearch() {
    if (expanded) updateDock({ mode: 'split' })
    side(true)
    showFiles(false)
    search('')
  }
  useLayoutEffect(() => apply(s), [s])
  const previousPending = useRef(new Set<string>())
  useEffect(() => {
    for (const key of pending)
      if (!previousPending.current.has(key))
        void alertUser(s, rows.find((x) => x.id === key)?.title || 'PiLite', 'notifyInput').catch(report)
    previousPending.current = pending
  }, [pending])
  useEffect(() => {
    if (tab || expanded || !current.completedUnread) return
    const read = () => {
      if (document.hidden || !document.hasFocus()) return
      setSessions((old) =>
        old.map((x) =>
          x.id === id && x.completedUnread ? { ...x, unread: false, completedUnread: false } : x,
        ),
      )
    }
    read()
    window.addEventListener('focus', read)
    document.addEventListener('visibilitychange', read)
    return () => {
      window.removeEventListener('focus', read)
      document.removeEventListener('visibilitychange', read)
    }
  }, [id, tab, expanded, current.completedUnread])
  useEffect(() => {
    if (!native) return
    // macOS zoom keeps the traffic lights visible; native full screen hides them.
    const sync = systemControls
      ? () => void native.isFullscreen().then(setFullscreen)
      : () => void native.isMaximized().then(max)
    if (systemControls) sync()
    const resize = native.onResized(sync)
    return () => {
      void resize.then((off) => off())
    }
  }, [systemControls])
  // Invalidate pending file checks as soon as the active chat or its guards change.
  useLayoutEffect(() => {
    const days = s.retentionDays
    if (!native || ![7, 30, 90].includes(days)) return
    let live = true
    let timer = setTimeout(clean, 3000)
    async function clean() {
      const cutoff = Date.now() - days * 86400000
      const recycled = new Set<Session>()
      for (const item of sessions) {
        if (!live) break
        if (
          !item.id ||
          item.pinned ||
          item.unread ||
          item.completedUnread ||
          connecting.has(item.id) ||
          busy.has(item.id) ||
          pending.has(item.id) ||
          drafts.has(item.id) ||
          item.id === id ||
          !Number.isFinite(item.updated) ||
          item.updated >= cutoff
        )
          continue
        try {
          const modified = await invoke<number | null>('session_modified', { id: item.id })
          if (!live || modified === null || !Number.isFinite(modified) || modified >= cutoff) continue
          await invoke('recycle_session', { id: item.id, expectedModified: modified })
          recycled.add(item)
        } catch (e) {
          if (live) report(e)
        }
      }
      // Keep failed entries for retry, and never remove a newer version of a row.
      if (recycled.size) setSessions((prev) => prev.filter((x) => !recycled.has(x)))
      if (live) {
        const midnight = new Date().setHours(24, 0, 0, 0)
        timer = setTimeout(clean, midnight - Date.now())
      }
    }
    return () => {
      live = false
      clearTimeout(timer)
    }
  }, [s.retentionDays, sessions, busy, connecting, pending, drafts, id])
  useEffect(() => {
    if (!message) return
    const timer = setTimeout(() => notice(''), 7000)
    return () => clearTimeout(timer)
  }, [message])
  function select(session: Session) {
    active(session.id)
    if (session.unread)
      setSessions((old) =>
        old.map((x) => (x.id === session.id ? { ...x, unread: false, completedUnread: false } : x)),
      )
    search(undefined)
    showFiles(false)
  }
  function start(root = '') {
    if (root && root === current.root) notify(root, { action: 'refresh' })
    if (root && !projects.some((x) => x.root === root)) setProjects((old) => [...old, { root }])
    const next = fresh(root)
    setDraft(next)
    select(next)
  }
  async function fork(
    session: Session,
    title = t('分支') + ' · ' + session.title,
    draftText = '',
    isSide = false,
  ) {
    const next = { ...fresh(session.root), title, isSide }
    await invoke('fork_session', { source: session.id, id: next.id })
    // Model and effort follow the source; never inherit a broader approval mode.
    for (const field of ['model', 'effort']) {
      const value = localStorage.getItem(`pilite.chat.${session.id}.${field}`)
      if (value) localStorage.setItem(`pilite.chat.${next.id}.${field}`, value)
    }
    setSessions((old) => [next, ...old])
    select(next)
    if (draftText) setTimeout(() => insert(draftText), 100)
  }
  const writes = useRef<{ busy: boolean; pending?: Settings }>({ busy: false })
  async function save(next: Settings) {
    // Translations read the document language during render.
    document.documentElement.lang = next.language
    set(next)
    // Serialize writes and coalesce rapid slider/input changes even after the panel closes.
    const queue = writes.current
    queue.pending = next
    if (queue.busy) return
    queue.busy = true
    try {
      while (queue.pending) {
        const snapshot = queue.pending
        queue.pending = undefined
        await invoke('save_settings', { settings: snapshot }).catch(report)
      }
    } finally {
      queue.busy = false
    }
  }
  useEffect(() => {
    function locate(e: Event) {
      if (!root || (e as CustomEvent).detail.root !== root) return
      side(true)
      showFiles(true)
      expand(true)
    }
    window.addEventListener('pilite:locate', locate)
    return () => window.removeEventListener('pilite:locate', locate)
  }, [root])
  useEffect(() => {
    function key(e: KeyboardEvent) {
      if (tab || e.defaultPrevented || e.isComposing) return
      if (e.key === 'Escape' && expanded) {
        updateDock({ mode: 'split' })
        return
      }
      if (e.key === 'Escape' && filter !== undefined) search(undefined)
      if (!e.ctrlKey && !e.metaKey) return
      switch (e.key.toLowerCase()) {
        case 'tab':
          if (tabs.length < 2) return
          open(tabs[(tabs.indexOf(path) + (e.shiftKey ? -1 : 1) + tabs.length) % tabs.length])
          break
        case 'n':
          start()
          break
        case 'b':
          toggleSidebar()
          break
        case 'k':
          openSearch()
          break
        case ',':
          settings('general')
          break
        case '`':
          if (root) {
            if (terminal && !collapsed) closeFile(path)
            else showTerminal()
          }
          break
        default:
          return
      }
      e.preventDefault()
    }
    function config(e: Event) {
      void save({ ...s, ...(e as CustomEvent).detail })
    }
    function clone(e: Event) {
      const { source, title, draft, side } = (e as CustomEvent).detail
      void fork(source, title, draft, side).catch(report)
    }
    window.addEventListener('keydown', key)
    window.addEventListener('pilite:chat-settings', config)
    window.addEventListener('pilite:clone', clone)
    return () => {
      window.removeEventListener('keydown', key)
      window.removeEventListener('pilite:chat-settings', config)
      window.removeEventListener('pilite:clone', clone)
    }
  })
  function update(session: Session, patch: Partial<Session>) {
    setSessions((old) => {
      const next = { ...session, ...patch, updated: Date.now() }
      return old.some((x) => x.id === session.id)
        ? old.map((x) => (x.id === session.id ? { ...x, ...patch, updated: next.updated } : x))
        : [next, ...old]
    })
  }
  const rows = [...sessions]
  if (!rows.some((x) => x.id === draft.id)) rows.push(draft)
  const workspace = {
    root,
    busy: rows.some((x) => x.root === root && (busy.has(x.id) || connecting.has(x.id) || pending.has(x.id))),
    onWorktree: start,
    onOpen: open,
    onTerminal: showTerminal,
    onMention: (p: string) => {
      if (expanded) updateDock({ mode: 'split' })
      insert(p.includes(' ') ? `@"${p}" ` : `@${p} `)
    },
  }
  const searchInput = filter !== undefined && (
    <input
      autoFocus
      data-session-search
      aria-label={t('搜索会话')}
      placeholder={t('搜索会话')}
      value={filter}
      onChange={(e) => search(e.target.value)}
    />
  )
  const showTree = !!root && (!s.filesTab || files)
  const name = projectName(projects.find((p) => p.root === root) ?? { root })
  const exitState = () => ({
    running: !!(busy.size || pending.size),
    drafts: drafts.size > 0,
    dirty: hasPendingFiles(),
  })
  const latestExitState = useRef(exitState)
  const [quit] = useState(() =>
    exitGuard(
      () => latestExitState.current(),
      ask,
      (restartUpdate, uninstall) => invoke<void>('quit', { restartUpdate, uninstall }),
    ),
  )
  const trayAction = useRef<(payload: string) => void>(() => {})
  useLayoutEffect(() => {
    latestExitState.current = exitState
    trayAction.current = (payload) => {
      if (payload === 'exit') return void quit().catch(report)
      const session = sessions.find((x) => x.id === payload && !x.archived)
      if (payload !== 'new' && !session) return
      if (tab) settings(undefined)
      if (expanded) updateDock({ mode: 'split' })
      if (session) select(session)
      else start()
    }
  })
  useEffect(() => {
    if (!native) return
    const recent = sessions
      .filter((x) => !x.archived)
      .sort((a, b) => Number(busy.has(b.id)) - Number(busy.has(a.id)) || b.updated - a.updated)
      .slice(0, 12)
      .map((x) => ({ id: x.id, title: (busy.has(x.id) ? '● ' : '') + x.title }))
    const labels = ['PiLite', t('新建对话'), t('退出'), t('最近对话'), t('更多')]
    void invoke('tray_menu', { labels, recent }).catch(console.warn)
  }, [s.language, sessions, busy])
  useEffect(() => {
    if (!native) return
    let disposed = false
    const ready = listen<string>('tray-action', ({ payload }) => trayAction.current(payload))
    void ready
      .then(() => {
        if (!disposed) return invoke('enable_exit_guard')
      })
      .catch(report)
    return () => {
      disposed = true
      void ready.then((off) => off()).catch(console.warn)
    }
  }, [])
  return (
    <div
      className={systemControls ? 'shell mac-shell' : 'shell'}
      style={{
        '--side-width': `${visible ? sideWidth : 0}px`,
        '--file-width': `${fileWidth}px`,
        '--files-height': `${filesHeight}px`,
      } as CSSProperties}
      onClickCapture={(e) => {
        // Blur or pointerdown would move filtered rows before the result click lands.
        if (filter !== undefined && !(e.target as Element).closest('[data-session-search]')) search(undefined)
      }}
      onContextMenu={(e) => {
        if (!(e.target as Element).closest('textarea,input,[contenteditable]')) e.preventDefault()
      }}
    >
      <TooltipLayer />
      {systemControls ? (
        <MacToolbar
          sideWidth={visible && !expanded ? sideWidth : undefined}
          toggleSidebar={toggleSidebar}
          title={current.title || t('新任务')}
          searching={filter !== undefined}
          toggleSearch={() => (filter === undefined ? openSearch() : search(undefined))}
          newTask={() => start()}
          fullscreen={fullscreen}
          paneToggle={collapsed && paneToggle}
        />
      ) : (
        <div className="titlebar" data-tauri-drag-region>
          <img width={16} height={16} src={logo} />
          <button aria-label={t('最小化')} onClick={() => void native?.minimize()}>
            <Minus />
          </button>
          <button aria-label={t(maximized ? '还原' : '最大化')} onClick={() => void native?.toggleMaximize()}>
            {maximized ? <Copy /> : <Square />}
          </button>
          <button aria-label={t('关闭')} onClick={() => void native?.close()}>
            <X />
          </button>
        </div>
      )}
      <div className="columns">
        <aside className="side" hidden={!visible || expanded} style={{ width: 'var(--side-width)' }}>
          {systemControls ? (
            searchInput && <div className="mac-search">{searchInput}</div>
          ) : (
            <div className="side-head">
              {searchInput || <b>PiLite</b>}
              <button data-tip={t('新建任务 (Ctrl+N)')} onClick={() => start()}>
                <Icon name="plus" size={13} />
                {t('新建')}
              </button>
              <button
                data-session-search
                aria-expanded={filter !== undefined}
                aria-label={t('搜索会话 (Ctrl+K)')}
                onClick={() => {
                  search(filter === undefined ? '' : undefined)
                  showFiles(false)
                }}
              >
                <Icon name="search" />
              </button>
              <button aria-label={t('显示或隐藏侧栏 (Ctrl+B)')} onClick={() => side(false)}>
                <Icon name="panel" />
              </button>
            </div>
          )}
          {s.filesTab && root && (
            <div className="side-tabs">
              {['会话', '文件'].map((title, i) => (
                <button key={title} aria-pressed={files === !!i} onClick={() => showFiles(!!i)}>
                  {t(title)}
                </button>
              ))}
            </div>
          )}
          <div className="side-body">
            <section hidden={!!root && s.filesTab && files} className="side-sessions">
              <Sidebar
                projects={projects}
                sessions={sessions}
                busy={busy}
                pending={pending}
                drafts={drafts}
                filter={filter || ''}
                closeSearch={() => search(undefined)}
                active={id}
                setProjects={setProjects}
                setSessions={setSessions}
                start={start}
                select={select}
                files={(r) => {
                  if (root !== r) start(r)
                  showFiles(true)
                  expand(true)
                }}
                fork={(x) => void fork(x).catch(report)}
                error={report}
              />
            </section>
            {root && (
              <div
                hidden={!showTree}
                className="file-tree"
                style={{ height: s.filesTab ? '100%' : tree ? 'var(--files-height)' : 'auto' }}
              >
                {!s.filesTab && tree && (
                  <Divider
                    variable="--files-height"
                    value={filesHeight}
                    reset={defaultFilesHeight}
                    clamp={n => Math.max(116, Math.min(innerHeight - 218, n))}
                    onChange={height}
                  />
                )}
                <header>
                  <button className="file-heading" onClick={() => !s.filesTab && expand(!tree)}>
                    {!s.filesTab && <Icon name={tree ? 'chevDown' : 'chevRight'} size={12} />}
                    {t('文件')}
                  </button>
                  <WorkspaceActions {...workspace} />
                </header>
                <div hidden={!tree && !s.filesTab} className="file-body">
                  <Workspace
                    {...workspace}
                    onBranch={setBranch}
                    onIndexError={current === draft && (!visible || !showTree || (!tree && !s.filesTab)) ? report : undefined}
                  />
                </div>
              </div>
            )}
          </div>
          <footer>
            <button
              data-tip={shortcutLabel('设置 (Ctrl+,)', systemControls)}
              onClick={() => settings('general')}
            >
              <Icon name="settings" size={16} />
              {t('设置')}
            </button>
            {native && (
              <UpdateButton directory={s.chatDirectory || s.defaultChatDirectory || ''}
                quit={(restart) => void quit(restart).catch(report)} />
            )}
          </footer>
          <Divider
            variable="--side-width"
            value={sideWidth}
            reset={286}
            clamp={n => Math.max(220, Math.min(n, innerWidth - 400))}
            onChange={width}
          />
        </aside>
        <main className="center" hidden={expanded}>
          {!systemControls && (
            <header className="crumbs">
              {!visible && (
                <button aria-label={t('显示或隐藏侧栏 (Ctrl+B)')} onClick={() => side(true)}>
                  <Icon name="panel" />
                </button>
              )}
              <span>
                {sessions.includes(current) && `${root ? name + '  /  ' : ''}${current.title || t('新任务')}`}
              </span>
              {collapsed && paneToggle}
            </header>
          )}
          {rows
            .filter((x) => x.id === id || busy.has(x.id) || pending.has(x.id))
            .map((x) => (
              <div key={x.id} className="chat-host" hidden={x.id !== id}>
                <Chat
                  active={x.id === id}
                  session={x}
                  settings={s}
                  onSettings={(page = 'general') => settings(page)}
                  onOpenFile={open}
                  onTitle={(title) => update(x, { title })}
                  welcome={
                    !sessions.includes(x) ? (
                      <Welcome
                        projects={projects}
                        root={x.root}
                        branch={x.root === root ? branch : ''}
                        select={start}
                        report={report}
                      />
                    ) : null
                  }
                  onComplete={() => {
                    const unread = x.id !== id || expanded || !!tab || document.hidden || !document.hasFocus()
                    update(x, { unread, completedUnread: unread })
                    void alertUser(s, x.title, 'notifyComplete').catch(report)
                  }}
                  onBusy={(value) => {
                    if (value) update(x, { unread: false, completedUnread: false })
                    mark((old) => {
                      const next = new Set(old)
                      if (value) next.add(x.id)
                      else next.delete(x.id)
                      return next
                    })
                  }}
                />
              </div>
            ))}
        </main>
        <div
          className="document-host"
          hidden={!root || !path || collapsed}
          data-expanded={expanded}
          style={{ width: expanded ? undefined : 'var(--file-width)' }}
        >
          {!expanded && (
            <Divider
              variable="--file-width"
              value={fileWidth}
              reset={480}
              clamp={n => Math.max(260, Math.min(innerWidth - (visible ? sideWidth : 0) - 320, n))}
              onChange={resize}
            />
          )}
          {terminal ? renderTabs(() => closeFile(path)) : path && (
            <FilePane
              root={root}
              path={path}
              onClose={() => closeFile(path)}
              confirmOnOpen={confirm}
              renderTabs={renderTabs}
            />
          )}
          {/* Keep PTYs mounted when a different file or project is selected. */}
          {[...documents].flatMap(([project, dock]) =>
            dock.tabs.filter(isTerminal).map((id) => {
              const active = !collapsed && root === project && path === id
              return (
                <div className="term-host" hidden={!active} key={project + id}>
                  <Suspense fallback={t('终端正在启动')}>
                    <Terminal active={active} root={project} add={addTerminal} />
                  </Suspense>
                </div>
              )
            }),
          )}
        </div>
      </div>
      {tab && (
        <Suspense fallback={null}>
          <SettingsPanel
            root={root}
            settings={s}
            initialTab={tab}
            onSave={save}
            onUninstall={native && systemControls ? () => quit(false, s.language) : undefined}
            onClose={() => settings(undefined)}
          />
        </Suspense>
      )}
      {message && (
        <button className="shell-notice" onClick={() => notice('')}>
          {message}
        </button>
      )}
    </div>
  )
}
async function boot() {
  // Read the actual frame before first paint so the custom buttons never overlap AppKit's.
  const [saved, systemControls] = await Promise.all([
    native ? invoke<Partial<Settings>>('initialize') : undefined,
    native?.isDecorated().catch(() => navigator.platform.startsWith('Mac')),
  ])
  const settings = { ...defaultSettings, ...saved }
  // Older versions only saved the ID. Fill the label before the first paint, without starting Pi.
  const model = preferredModel(settings)
  if (native && model && !cachedModelName(model)) {
    const name = await invoke<string | null>('bundled_model_name', { model }).catch(() => null)
    if (name) rememberModelName(model, name)
  }
  apply(settings)
  createRoot(document.getElementById('root')!).render(<App initial={settings} systemControls={systemControls} />)
}
const target = document.getElementById('root')
if (target)
  void boot().catch((e) => {
    apply(defaultSettings)
    createRoot(target).render(
      <main style={{ padding: 32, userSelect: 'text' }}>
        <h2 data-tauri-drag-region>PiLite</h2>
        <p>{t('无法加载本地配置或会话目录，请检查文件和访问权限。')}</p>
        <pre style={{ whiteSpace: 'pre-wrap' }}>{String(e)}</pre>
        <button style={{ padding: 10 }} onClick={() => location.reload()}>
          {t('重试')}
        </button>
        <button style={{ padding: 10 }} onClick={() => void invoke('quit')}>
          {t('退出')}
        </button>
      </main>,
    )
  })
