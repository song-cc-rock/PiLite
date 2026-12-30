import { useEffect, useRef, useState, type MouseEvent } from 'react'
import { invoke } from '@tauri-apps/api/core'
import { ask } from '@tauri-apps/plugin-dialog'
import { revealItemInDir } from '@tauri-apps/plugin-opener'
import { Icon } from './Icon'
import { t } from './i18n'
import type { Session } from './types'
import { stop } from './rpc'

export type Project = { root: string; name?: string; pinned?: boolean }
export const projectName = (p: Project) =>
  p.root ? p.name || p.root.split(/[\\/]/).filter(Boolean).at(-1) || p.root : t('会话')
export function insert(text: string) {
  window.dispatchEvent(new CustomEvent('pilite:insert', { detail: text }))
}
export const byPin = (a: Project, b: Project) => Number(!!b.pinned) - Number(!!a.pinned)
function age(date: number) {
  const min = Math.floor((Date.now() - date) / 60000)
  if (min < 1) return t('刚刚')
  const [unit, n] =
    min < 60 ? ['minute', min] : min < 1440 ? ['hour', Math.floor(min / 60)] : ['day', Math.floor(min / 1440)]
  return new Intl.RelativeTimeFormat(document.documentElement.lang, { style: 'narrow' }).format(
    -Number(n),
    unit as Intl.RelativeTimeFormatUnit,
  )
}
type Props = {
  projects: Project[]
  sessions: Session[]
  active: string
  filter: string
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
export default function Sidebar(p: Props) {
  const [archive, view] = useState<string>(),
    [fold, setFold] = useState<string[]>([])
  const [popup, setPopup] = useState<{ x: number; y: number; items: (Action | null)[] }>()
  const [rename, edit] = useState<string>(),
    menu = useRef<HTMLDivElement>(null)
  const [now, tick] = useState(Date.now())
  useEffect(() => {
    const id = setInterval(() => tick(Date.now()), 60000)
    return () => clearInterval(id)
  }, [])
  const groups = [...p.projects].sort(byPin)
  if (p.sessions.some((s) => !s.root)) groups.push({ root: '' })
  const currentId = useRef(p.active)
  currentId.current = p.active
  async function reference(s: Session) {
    const [id, text] = await Promise.all([
      invoke<string>('session_identity', { id: s.id }),
      invoke<string>('session_reference', { id: s.id }),
    ])
    if (currentId.current === p.active)
      window.dispatchEvent(new CustomEvent('pilite:reference', { detail: { id, title: s.title, text } }))
  }
  const selected = p.sessions.find((x) => x.id === p.active)
  useEffect(() => {
    if (selected) {
      setFold((old) => old.filter((k) => k !== selected.root))
      view(selected.archived ? selected.root : undefined)
    }
  }, [p.active])
  useEffect(() => {
    if (!popup) return
    const close = (e: PointerEvent) => {
      if (!menu.current?.contains(e.target as Node)) setPopup(undefined)
    }
    const key = (e: KeyboardEvent) => {
      if (e.key === 'Escape') setPopup(undefined)
      if (e.altKey || e.metaKey || e.ctrlKey) return
      const item = popup.items.find((x) => x?.key === e.key.toUpperCase())
      if (item && !item.disabled) {
        e.preventDefault()
        setPopup(undefined)
        item.run()
      }
    }
    document.addEventListener('pointerdown', close)
    document.addEventListener('keydown', key)
    menu.current?.querySelector('button')?.focus()
    return () => {
      document.removeEventListener('pointerdown', close)
      document.removeEventListener('keydown', key)
    }
  }, [popup])
  function change(rows: Session[], update: Partial<Session>) {
    const ids = new Set(rows.map((x) => x.id))
    p.setSessions((old) => old.map((x) => (ids.has(x.id) ? { ...x, ...update } : x)))
  }
  async function remove(rows: Session[]) {
    if (
      !rows.length ||
      !(await ask(t('会话文件将移入回收站，旧版对话仅从列表移除。') + ` (${rows.length})`, {
        title: t('删除…'),
        kind: 'warning',
      }))
    )
      return
    for (const s of rows) {
      await stop(s.id)
      await invoke('recycle_session', { id: s.id })
      p.setSessions((old) => old.filter((x) => x.id !== s.id))
    }
    if (rows.some((x) => x.id === p.active)) p.start(selected?.root || '')
  }
  function project(pj: Project, update: Partial<Project>) {
    p.setProjects(p.projects.map((x) => (x.root === pj.root ? { ...x, ...update } : x)))
  }
  function actions(e: MouseEvent, pj: Project, s?: Session) {
    e.preventDefault()
    e.stopPropagation()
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
      const busy = p.busy.has(s.id)
      const archiveRow = () =>
        add(
          s.archived ? '取消归档' : '归档',
          s.archived ? 'restore' : 'archive',
          () => change([s], { archived: !s.archived }),
          busy,
          'A',
        )
      if (s.archived) archiveRow()
      add(
        s.pinned ? '取消置顶' : '置顶',
        s.pinned ? 'unpin' : 'pin',
        () => change([s], { pinned: !s.pinned }),
        false,
        'P',
      )
      add('重命名', 'edit', () => edit(s.id), false, 'R')
      add('分支', 'fork', () => p.fork(s), busy, 'F')
      if (!s.archived) archiveRow()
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
      add(
        '删除…',
        'trash',
        () => void remove([s]).catch(p.error),
        busy || p.drafts.has(s.id) || p.pending.has(s.id),
        'D',
      )
    } else {
      const rows = p.sessions.filter((x) => x.root === root),
        available = rows.filter((x) => !p.busy.has(x.id) && !p.drafts.has(x.id) && !p.pending.has(x.id))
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
        const ready = available.filter((x) => !x.archived && !x.pinned && x.id !== p.active),
          older = ready.filter((x) => x.updated < now - 7 * 86400000)
        add(
          '归档 7 天前的会话',
          'archive',
          () => change(older, { archived: true }),
          false,
          undefined,
          older.length,
        )
        add(
          '归档全部会话',
          'archive',
          () => change(ready, { archived: true }),
          false,
          undefined,
          ready.length,
        )
      }
      add('查看已归档', 'archive', () => view(root), false, undefined, rows.filter((x) => x.archived).length)
      if (root)
        add(
          '删除全部会话…',
          'trash',
          () => void remove(available).catch(p.error),
          false,
          undefined,
          available.length,
        )
    }
    const r = e.currentTarget.getBoundingClientRect(),
      cursor = e.type === 'contextmenu',
      h = items.reduce((n, x) => n + (x ? 30 : 9), 12)
    const x = cursor ? e.clientX : r.right - (s ? 208 : 262),
      y = cursor ? e.clientY : r.bottom + 4
    setPopup({
      x: Math.min(innerWidth - 270, Math.max(6, x)),
      y: y + h > innerHeight ? Math.max(6, (cursor ? y : r.top) - h - 4) : y,
      items,
    })
  }
  function row(pj: Project, s?: Session) {
    const { root } = pj,
      name = s?.title || projectName(pj),
      id = s?.id ?? root,
      hidden = fold.includes(root),
      toggle = () => setFold(hidden ? fold.filter((k) => k !== root) : [...fold, root])
    const select = () => (s ? p.select(s) : toggle())
    return (
      <div
        className={'side-row ' + (s ? 'session' : 'project') + (s?.id === p.active ? ' chosen' : '')}
        key={id}
        onContextMenu={(e) => actions(e, pj, s)}
        onKeyDown={(e) => {
          if (e.key === 'F2' && id) edit(id)
        }}
      >
        {!s ? (
          <button aria-expanded={!hidden} onClick={toggle}>
            <Icon name={hidden ? 'chevRight' : 'chevDown'} size={12} />
          </button>
        ) : (
          <i />
        )}
        {(s ?? pj).pinned && <Icon name="pin" size={12} />}
        {rename === id ? (
          <input
            autoFocus
            defaultValue={name}
            onFocus={(e) => e.target.select()}
            onBlur={() => edit(undefined)}
            onKeyDown={(e) => {
              const value = e.currentTarget.value.trim()
              if (e.key === 'Escape') edit(undefined)
              if (e.key === 'Enter' && value && !e.nativeEvent.isComposing) {
                if (s) change([s], { title: value })
                else project(pj, { name: value })
                edit(undefined)
              }
            }}
          />
        ) : (
          <button className="row-title" title={s ? name : root} onClick={select}>
            <span>{name}</span>
          </button>
        )}
        {s &&
          (p.pending.has(s.id) ? (
            <small style={{ color: 'var(--warning)' }}>{t('需要输入')}</small>
          ) : p.busy.has(s.id) ? (
            <i className="spin" />
          ) : (
            <small>{p.drafts.has(s.id) ? t('草稿') : age(s.updated)}</small>
          ))}
        <div className="side-actions">
          {s ? (
            <button
              disabled={p.busy.has(s.id)}
              title={t(s.archived ? '取消归档' : '归档')}
              onClick={() => change([s], { archived: !s.archived })}
            >
              <Icon name={s.archived ? 'restore' : 'archive'} />
            </button>
          ) : (
            root && (
              <button title={t('新建对话')} onClick={() => p.start(root)}>
                <Icon name="plus" />
              </button>
            )
          )}
          <button title={t('更多操作')} onClick={(e) => actions(e, pj, s)}>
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
        <button onClick={() => view(undefined)}>
          ‹ {t('已归档')} · {projectName(groups.find((x) => x.root === archive) ?? { root: archive })}
        </button>
      )}
      {groups.map((group) => {
        if (archive !== undefined && group.root !== archive) return null
        const match = (group.root + ' ' + projectName(group)).toLowerCase().includes(query)
        const rows = p.sessions
          .filter(
            (s) =>
              s.root === group.root &&
              !!s.archived === (archive !== undefined) &&
              (match || s.title.toLowerCase().includes(query)),
          )
          .sort((a, b) => byPin(a, b) || b.updated - a.updated)
        if (!match && !rows.length) return null
        return (
          <div key={group.root} className="side-group">
            {archive === undefined && row(group)}
            {(query || archive !== undefined || !fold.includes(group.root)) && rows.map((s) => row(group, s))}
          </div>
        )
      })}
      {popup && (
        <div
          className="shell-menu"
          ref={menu}
          style={{ left: popup.x, top: popup.y, minWidth: popup.items.some((x) => x?.key) ? 208 : 262 }}
        >
          {popup.items.map((item, i) =>
            item ? (
              <button
                key={i}
                disabled={item.disabled}
                className={item.danger ? 'danger' : ''}
                onClick={() => {
                  setPopup(undefined)
                  item.run()
                }}
              >
                <Icon name={item.icon} size={13} />
                {item.label}
                <kbd>{item.key}</kbd>
              </button>
            ) : (
              <hr key={i} />
            ),
          )}
        </div>
      )}
    </div>
  )
}
