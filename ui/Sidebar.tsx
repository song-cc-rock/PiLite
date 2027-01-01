import { useEffect, useMemo, useRef, useState, type MouseEvent, type KeyboardEvent as ReactKeyEvent } from 'react'
import { invoke } from '@tauri-apps/api/core'
import { ask } from '@tauri-apps/plugin-dialog'
import { revealItemInDir } from '@tauri-apps/plugin-opener'
import { Icon } from './Icon'
import { t } from './i18n'
import type { Session } from './types'
import './sidebar.css'
import { stop } from './rpc'

export type Project = { root: string; name?: string; pinned?: boolean }
export const projectName = (p: Project) =>
  p.root ? p.name || p.root.split(/[\\/]/).filter(Boolean).at(-1) || p.root : t('会话')
export function insert(text: string) {
  window.dispatchEvent(new CustomEvent('pilite:insert', { detail: text }))
}
export const byPin = (a: Project, b: Project) => Number(!!b.pinned) - Number(!!a.pinned)
function age(date: number, formatter: Intl.RelativeTimeFormat) {
  const min = Math.floor((Date.now() - date) / 60000)
  if (min < 1) return t('刚刚')
  const [unit, n] =
    min < 60 ? ['minute', min] : min < 1440 ? ['hour', Math.floor(min / 60)] : ['day', Math.floor(min / 1440)]
  return formatter.format(-Number(n), unit as Intl.RelativeTimeFormatUnit)
}
type Props = {
  projects: Project[]
  sessions: Session[]
  active: string
  filter: string
  closeSearch?: () => void
  busy: Set<string>
  pending: Set<string>
  drafts: Set<string>
  setProjects: (p: Project[]) => void
  setSessions: React.Dispatch<React.SetStateAction<Session[]>>
  select: (s: Session) => void
  start: (root: string) => void
  files: (root: string) => void
  fork: (s: Session) => void
  error: (e: unknown) => void
}
type Action = {
  label: string
  icon: string
  run: () => void
  disabled?: boolean
  danger?: boolean
  key?: string
}
function running(p: Props, id: string) {
  return p.busy.has(id) || p.pending.has(id)
}
function canBatchArchive(p: Props, x: Session) {
  return !x.archived && !x.pinned && !x.unread && !running(p, x.id) && x.id !== p.active
}
function canDelete(p: Props, id: string) {
  return !running(p, id) && !p.drafts.has(id)
}
export default function Sidebar(p: Props) {
  const [archive, view] = useState<string>(),
    [fold, setFold] = useState<string[]>([])
  const [popup, setPopup] = useState<{
    root: string
    id?: string
    anchor: HTMLElement
    x?: number
    y?: number
  }>()
  const [rename, edit] = useState<string>(),
    menu = useRef<HTMLDivElement>(null)
  const [, tick] = useState(Date.now())
  useEffect(() => {
    const id = setInterval(() => tick(Date.now()), 60000)
    return () => clearInterval(id)
  }, [])
  const language = document.documentElement.lang
  const formatter = useMemo(() => new Intl.RelativeTimeFormat(language || undefined, { style: 'narrow' }), [language])
  const groups = useMemo(() => {
    const projects = [...p.projects].sort(byPin)
    if (p.sessions.some(s => !s.root)) projects.push({ root: '' })
    return projects
  }, [p.projects, p.sessions])
  const byRoot = useMemo(() => {
    const index = new Map<string, Session[]>()
    for (const s of p.sessions) {
      if (!!s.archived !== (archive !== undefined)) continue
      const rows = index.get(s.root)
      if (rows) rows.push(s)
      else index.set(s.root, [s])
    }
    for (const rows of index.values()) rows.sort((a, b) => byPin(a, b) || b.updated - a.updated)
    return index
  }, [p.sessions, archive])
  const latest = useRef(p)
  latest.current = p
  async function reference(s: Session) {
    const [id, text] = await Promise.all([
      invoke<string>('session_identity', { id: s.id }),
      invoke<string>('session_reference', { id: s.id }),
    ])
    if (latest.current.active === p.active)
      window.dispatchEvent(new CustomEvent('pilite:reference', { detail: { id, title: s.title, text } }))
  }
  const selected = p.sessions.find((x) => x.id === p.active)
  useEffect(() => {
    if (selected) setFold(old => old.includes(selected.root) ? old.filter(k => k !== selected.root) : old)
    view(selected?.archived ? selected.root : undefined)
    setPopup(undefined)
  }, [p.active])
  useEffect(() => {
    if (archive !== undefined && !p.sessions.some((x) => x.root === archive && x.archived)) view(undefined)
  }, [archive, p.sessions])
  function dismiss() {
    setPopup(undefined)
    popup?.anchor.focus()
  }
  useEffect(() => {
    if (!popup) return
    if (!menu.current) {
      setPopup(undefined)
      return
    }
    const close = (e: PointerEvent) => {
      if (!menu.current?.contains(e.target as Node)) setPopup(undefined)
    }
    const key = (e: KeyboardEvent) => {
      if (e.isComposing) return
      if (e.key === 'Escape' || e.key === 'Tab') {
        if (e.key === 'Escape') e.preventDefault()
        dismiss()
        return
      }
      if (e.altKey || e.metaKey || e.ctrlKey || e.shiftKey) return
      const buttons = Array.from(menu.current?.querySelectorAll<HTMLButtonElement>('button:enabled') ?? [])
      const i = buttons.findIndex((x) => x === document.activeElement)
      const item = buttons.find((x) => x.dataset.shortcut === e.key.toUpperCase())
      if (item) item.click()
      else if (e.key === 'ArrowDown') buttons[(i + 1) % buttons.length]?.focus()
      else if (e.key === 'ArrowUp') buttons.at(i <= 0 ? -1 : i - 1)?.focus()
      else if (e.key === 'Home') buttons[0]?.focus()
      else if (e.key === 'End') buttons.at(-1)?.focus()
      else return
      e.preventDefault()
    }
    document.addEventListener('pointerdown', close)
    document.addEventListener('keydown', key)
    menu.current.querySelector<HTMLButtonElement>('button:enabled')?.focus()
    return () => {
      document.removeEventListener('pointerdown', close)
      document.removeEventListener('keydown', key)
    }
  }, [popup])
  function change(rows: Session[], update: Partial<Session>) {
    const ids = new Set(rows.map((x) => x.id))
    p.setSessions((old) => old.map((x) => (ids.has(x.id) ? { ...x, ...update } : x)))
  }
  function archiveRows(rows: Session[], archived: boolean, batch = false) {
    const ids = new Set(rows.map((x) => x.id))
    p.setSessions((old) =>
      old.map((x) => {
        if (!ids.has(x.id) || running(p, x.id) || (batch && !canBatchArchive(p, x))) return x
        return { ...x, archived, pinned: false, unread: false, completedUnread: false }
      }),
    )
  }
  async function remove(rows: Session[], group?: Project) {
    if (!rows.length) return
    const question = group
      ? t('删除“{0}”的 {1} 个会话（含已归档）？')
          .replace('{1}', String(rows.length))
          .replace('{0}', () => projectName(group))
      : t('删除“{0}”？').replace('{0}', () => rows[0].title)
    if (
      !(await ask(question + '\n' + t('会话文件将移入回收站，旧版对话仅从列表移除。'), {
        title: t('删除…'),
        kind: 'warning',
      }))
    )
      return
    // The confirmation dialog and each IPC call can outlive the original eligibility snapshot.
    const eligible = (id: string) =>
      canDelete(latest.current, id) && latest.current.sessions.some((x) => x.id === id)
    for (const s of rows) {
      if (!eligible(s.id)) continue
      await stop(s.id)
      if (!eligible(s.id)) continue
      await invoke('recycle_session', { id: s.id })
      latest.current.setSessions((old) => old.filter((x) => x.id !== s.id))
      if (s.id === latest.current.active) latest.current.start(s.root)
    }
  }
  function project(pj: Project, update: Partial<Project>) {
    p.setProjects(p.projects.map((x) => (x.root === pj.root ? { ...x, ...update } : x)))
  }
  function actions(e: MouseEvent<HTMLElement> | ReactKeyEvent<HTMLElement>, pj: Project, s?: Session) {
    e.preventDefault()
    e.stopPropagation()
    const cursor = e.type === 'contextmenu' && 'clientX' in e
    setPopup({
      root: pj.root,
      id: s?.id,
      anchor: e.currentTarget.querySelector<HTMLButtonElement>('.row-title') ?? e.currentTarget,
      x: cursor ? e.clientX : undefined,
      y: cursor ? e.clientY : undefined,
    })
  }
  function buildMenu(pj: Project, s?: Session) {
    const { root } = pj,
      items: (Action | null)[] = []
    function add(
      name: string,
      icon: string,
      run: () => void,
      disabled = false,
      key?: string,
      count?: number,
    ) {
      items.push({
        label: t(name) + (count != null ? ' · ' + count : ''),
        icon,
        run,
        disabled: disabled || count === 0,
        key,
        danger: name.startsWith('删除'),
      })
    }
    if (s) {
      const busy = running(p, s.id)
      const archiveRow = () =>
        add(
          s.archived ? '取消归档' : '归档',
          s.archived ? 'restore' : 'archive',
          () => archiveRows([s], !s.archived),
          busy,
          'A',
        )
      if (s.archived) archiveRow()
      add(
        s.pinned ? '取消置顶' : '置顶',
        s.pinned ? 'unpin' : 'pin',
        () => change([s], { pinned: !s.pinned, archived: false }),
        false,
        'P',
      )
      add('重命名', 'edit', () => edit(s.id), false, 'R')
      add('分支', 'fork', () => p.fork(s), !!s.isSide || busy || running(p, p.active), 'F')
      if (!s.archived) {
        add(
          s.unread ? '标为已读' : '标为未读',
          s.unread ? 'read' : 'unread',
          () => change([s], { unread: !s.unread, completedUnread: false }),
          false,
          'U',
        )
        archiveRow()
      }
      add('插入到对话', 'chat', () => void reference(s).catch(p.error), false, 'I')
      add(
        '复制会话 ID',
        'copy',
        () =>
          void invoke<string>('session_identity', { id: s.id })
            .then((id) => navigator.clipboard.writeText(id))
            .catch(p.error),
        false,
        'C',
      )
      items.push(null)
      add('删除…', 'trash', () => void remove([s]).catch(p.error), !canDelete(p, s.id), 'D')
    } else {
      const rows = p.sessions.filter((x) => x.root === root),
        available = rows.filter((x) => canDelete(p, x.id))
      if (root) {
        add(pj.pinned ? '取消置顶项目' : '置顶项目', pj.pinned ? 'unpin' : 'pin', () =>
          project(pj, { pinned: !pj.pinned }),
        )
        add('重命名…', 'edit', () => edit(root))
        if (pj.name) add('重置名称', 'refresh', () => project(pj, { name: undefined }))
        add('在文件中打开', 'folder', () => p.files(root))
        add('在资源管理器中打开', 'reveal', () => void revealItemInDir(root).catch(p.error))
        items.push(null)
        const band = p.projects.filter((x) => !!x.pinned === !!pj.pinned),
          i = band.indexOf(pj)
        function move(offset: number) {
          const list = p.projects.slice(),
            a = list.indexOf(pj),
            b = list.indexOf(band[i + offset])
          ;[list[a], list[b]] = [list[b], list[a]]
          p.setProjects(list)
        }
        add('上移', 'chevUp', () => move(-1), i <= 0)
        add('下移', 'chevDown', () => move(1), i >= band.length - 1)
      }
      add(
        '折叠其他项目',
        'chevRight',
        () => setFold(groups.filter((x) => x.root !== root).map((x) => x.root)),
        !fold.includes(root) && groups.every((x) => x.root === root || fold.includes(x.root)),
      )
      add('展开全部项目', 'chevDown', () => setFold([]), !fold.length)
      items.push(null)
      if (root) {
        const cutoff = Date.now() - 7 * 86400000
        const ready = rows.filter((x) => canBatchArchive(p, x)),
          older = ready.filter((x) => x.updated < cutoff)
        add(
          '归档 7 天前的会话',
          'archive',
          () => archiveRows(older, true, true),
          false,
          undefined,
          older.length,
        )
        add('归档全部会话', 'archive', () => archiveRows(ready, true, true), false, undefined, ready.length)
      }
      add(
        '查看已归档',
        'archive',
        () => {
          p.closeSearch?.()
          view(root)
        },
        false,
        undefined,
        rows.filter((x) => x.archived).length,
      )
      if (root)
        add(
          '删除全部会话…',
          'trash',
          () => void remove(available, pj).catch(p.error),
          false,
          undefined,
          available.length,
        )
    }
    return items
  }
  function renderMenu() {
    if (!popup) return null
    const group = groups.find((g) => g.root === popup.root)
    const session = p.sessions.find((x) => x.id === popup.id)
    if (!group || (popup.id && !session)) return null
    const items = buildMenu(group, session)
    const r = popup.anchor.getBoundingClientRect()
    const width = session ? 208 : 262
    const h = items.reduce((n, x) => n + (x ? 30 : 9), 12)
    const x = popup.x ?? r.right - width
    const y = popup.y ?? r.bottom + 4
    const left = Math.max(6, Math.min(innerWidth - width - 6, x))
    const top = y + h > innerHeight ? Math.max(6, (popup.y ?? r.top) - h - 4) : y
    return (
      <div className="shell-menu" role="menu" ref={menu} style={{ left, top, minWidth: width }}>
        {items.map((item, i) =>
          item ? (
            <button
              key={i}
              role="menuitem"
              data-shortcut={item.key}
              disabled={item.disabled}
              className={item.danger ? 'danger' : ''}
              onClick={() => {
                dismiss()
                item.run()
              }}
            >
              <Icon name={item.icon} size={13} />
              {item.label}
              <kbd aria-hidden="true">{item.key}</kbd>
            </button>
          ) : (
            <hr key={i} />
          ),
        )}
      </div>
    )
  }
  function row(pj: Project, s?: Session, children: Session[] = []) {
    const { root } = pj,
      name = s?.title || projectName(pj),
      id = s?.id ?? root,
      hidden = !query && fold.includes(root),
      toggle = () => setFold(hidden ? fold.filter((k) => k !== root) : [...fold, root])
    const select = () => (s ? p.select(s) : toggle())
    const busy = !!s && running(p, s.id)
    const unread = s ? s.unread : hidden && children.some((x) => x.unread)
    const signal = busy ? t('任务运行中') : unread ? t('未读') : undefined
    function finish(value: string) {
      value = value.trim()
      if (value && value !== name) {
        if (s) change([s], { title: value })
        else project(pj, { name: value })
      }
      edit(undefined)
    }
    return (
      <div
        className={'side-row ' + (s ? 'session' : 'project') + (s?.id === p.active ? ' chosen' : '')}
        key={id}
        onContextMenu={(e) => actions(e, pj, s)}
        onKeyDown={(e) => {
          if (e.key === 'F2' && id) {
            e.preventDefault()
            edit(id)
          } else if (e.key === 'ContextMenu' || (e.key === 'F10' && e.shiftKey)) actions(e, pj, s)
        }}
      >
        {!s && (
          <button aria-label={t('展开或收起会话')} aria-expanded={!hidden} onClick={toggle}>
            <Icon name={hidden ? 'chevRight' : 'chevDown'} size={12} />
          </button>
        )}
        {(s ?? pj).pinned && <Icon name="pin" size={12} />}
        {rename === id ? (
          <input
            autoFocus
            defaultValue={name}
            onFocus={(e) => e.target.select()}
            aria-label={t('重命名')}
            onContextMenu={(e) => e.stopPropagation()}
            onBlur={(e) => finish(e.currentTarget.value)}
            onKeyDown={(e) => {
              e.stopPropagation()
              if (e.nativeEvent.isComposing) return
              if (e.key === 'Escape' || e.key === 'Enter') {
                e.preventDefault()
                finish(e.key === 'Enter' ? e.currentTarget.value : '')
              }
            }}
          />
        ) : (
          <button
            className="row-title"
            aria-description={signal}
            aria-current={s && s.id === p.active ? 'true' : undefined}
            style={s?.unread ? { fontWeight: 600 } : undefined}
            data-tip={s ? name : root}
            onClick={select}
          >
            <span>{name}</span>
          </button>
        )}
        {s && p.pending.has(s.id) ? (
          <small style={{ color: 'var(--warning)' }}>{t('需要输入')}</small>
        ) : busy ? (
          <i className="spin" role="img" aria-label={signal} />
        ) : unread ? (
          <i className="unread-dot" role="img" aria-label={signal} />
        ) : s && (
          <small>{p.drafts.has(s.id) ? t('草稿') : age(s.updated, formatter)}</small>
        )}
        <div className="side-actions" hidden={busy || !!s?.unread}>
          {s ? (
            <button
              disabled={busy}
              aria-label={t(s.archived ? '取消归档' : '归档')}
              onClick={() => archiveRows([s], !s.archived)}
            >
              <Icon name={s.archived ? 'restore' : 'archive'} />
            </button>
          ) : (
            root && (
              <button aria-label={t('新建对话')} onClick={() => p.start(root)}>
                <Icon name="plus" />
              </button>
            )
          )}
          <button
            aria-haspopup="menu"
            aria-expanded={popup?.root === root && popup.id === s?.id}
            aria-label={t('更多操作')}
            onClick={(e) => actions(e, pj, s)}
          >
            <Icon name="more" />
          </button>
        </div>
      </div>
    )
  }
  const query = p.filter.trim().toLowerCase()
  return (
    <div className="side-list">
      {archive !== undefined && (
        <button aria-label={t('返回会话')} onClick={() => view(undefined)}>
          ‹ {t('已归档')} · {projectName(groups.find((x) => x.root === archive) ?? { root: archive })}
        </button>
      )}
      {groups.map((group) => {
        if (archive !== undefined && group.root !== archive) return null
        const match = (group.root + ' ' + projectName(group)).toLowerCase().includes(query)
        const groupRows = byRoot.get(group.root) ?? []
        const rows = match ? groupRows : groupRows.filter(s => s.title.toLowerCase().includes(query))
        if (!match && !rows.length) return null
        return (
          <div key={group.root} className="side-group">
            {archive === undefined && row(group, undefined, rows)}
            {(query || archive !== undefined || !fold.includes(group.root)) && rows.map((s) => row(group, s))}
          </div>
        )
      })}
      {renderMenu()}
    </div>
  )
}
