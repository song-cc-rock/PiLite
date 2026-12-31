import {
  useEffect,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type ComponentProps,
  type MouseEvent,
  type ReactNode,
} from 'react'
import { Popup } from './workspacePopup'
import type { LocationEvent } from './markdownLinks'
import { ask } from '@tauri-apps/plugin-dialog'
import { revealItemInDir } from '@tauri-apps/plugin-opener'
import { Icon } from './Icon'
import { t } from './i18n'
import {
  absolute,
  base,
  join,
  kind,
  notify,
  parent,
  relative,
  request,
  Tool,
  useNotices,
  type Notice,
} from './workspaceShared'
import { canMove, openMode, FilePane as DocumentPane } from './workspaceDocument'
import './workspace.css'
// canMove checks a specific relative path, not the empty root. Keep paths
// with drafts after their pane has unmounted, just like workspaceDocument.
const documents = new Map<string, Set<string>>()
export function FilePane(props: ComponentProps<typeof DocumentPane>) {
  const { root, path } = props
  useLayoutEffect(() => {
    const rel = relative(root, path)
    const files = documents.get(root) ?? new Set<string>()
    documents.set(root, files)
    files.add(rel)
    return () => {
      if (canMove(root, rel)) files.delete(rel)
      if (!files.size) documents.delete(root)
    }
  }, [root, path])
  return <DocumentPane {...props} />
}
// Shell: busy must include connecting and background tasks for this root.
// onWorktree receives an approved canonical project path; use start(path).
// onOpen('') closes the clean editor before switching branches.

type Props = {
  root: string
  busy?: boolean
  onBranch?: (branch: string) => void
  onIndexError?: (error: unknown) => void
  onWorktree?: (path: string) => void
  onOpen: (path: string) => void
  onTerminal: () => void
  onMention: (path: string) => void
}
type Index = {
  top: boolean
  current: string
  branches: Record<string, string>
  trees: { path: string; name: string; branch: string | null; current: boolean }[]
  ignored: string[]
  changes: Record<string, string>
  added: number
  deleted: number
}
type Entry = { path: string; dir: boolean; ignored?: boolean }
type Menu = { x: number; y: number; row?: Entry; branches?: boolean }
type Action = 'folder' | 'rename' | 'recycle'
const labels = { folder: '新建文件夹', rename: '重命名', copy: '另存为副本', recycle: '移入回收站' }
const rootRow = { path: '', dir: true }
const indent = (depth: number) => Math.min(16 * depth, 120)
const position = (e: MouseEvent<HTMLButtonElement>) => {
  const rect = e.currentTarget.getBoundingClientRect()
  return { x: rect.right - 208, y: rect.bottom + 4 }
}
export function WorkspaceActions({ root, onTerminal, onMention }: Props) {
  const [status, setStatus] = useState<Notice>()
  useNotices(root, (n) => {
    if (n.action === 'state') setStatus(n)
    if (n.action === 'mention' && n.path) onMention(n.path)
  })
  return (
    <div className="ws-actions" onClick={(e) => e.stopPropagation()}>
      <Tool name="terminal" label="打开终端" disabled={!root} click={onTerminal} />
      <Tool
        name="changes"
        label="查看变更"
        active={status?.changes}
        disabled={!root || status?.count === 0}
        click={() => notify(root, { action: 'changes' })}
      />
      <Tool
        name="search"
        label="搜索文件"
        active={status?.search}
        disabled={!root}
        click={() => notify(root, { action: 'search' })}
      />
      <Tool
        name="collapseAll"
        label="收起所有文件夹"
        disabled={!root}
        click={() => notify(root, { action: 'collapse' })}
      />
      <Tool
        name="more"
        label="更多操作"
        disabled={!root}
        click={(e) => notify(root, { action: 'more', ...position(e) })}
      />
    </div>
  )
}
// Known paths (Git changes or search results) can be rendered without disk walks.
function hierarchy(paths: string[]) {
  const tree = new Map<string, Entry[]>()
  const seen = new Set<string>()
  for (const file of paths) {
    for (let path = file; path && !seen.has(path); path = parent(path)) {
      seen.add(path)
      const dir = parent(path)
      if (!tree.has(dir)) tree.set(dir, [])
      tree.get(dir)!.push({ path, dir: path !== file })
    }
  }
  for (const rows of tree.values())
    rows.sort((a, b) => Number(b.dir) - Number(a.dir) || a.path.localeCompare(b.path))
  return tree
}
function toggle(set: Set<string>, path: string) {
  const next = new Set(set)
  if (set.has(path)) next.delete(path)
  else next.add(path)
  return next
}
function readData(file: File) {
  return new Promise<string>((resolve, reject) => {
    const reader = new FileReader()
    reader.onload = () => resolve(String(reader.result).split(',')[1] ?? '')
    reader.onerror = () => reject(reader.error)
    reader.readAsDataURL(file)
  })
}
export default function Workspace(props: Props) {
  return props.root ? <Browser key={props.root} {...props} /> : null
}
function Browser({ root, onOpen, onMention, busy, onWorktree, onBranch, onIndexError }: Props) {
  const [creating, setCreating] = useState(false)
  const [branchName, setBranchName] = useState('')
  const [gitPending, setGitPending] = useState(false)
  const available = useRef(false)
  useLayoutEffect(() => {
    available.current = !busy
    return () => {
      available.current = false
    }
  }, [busy])
  const [revision, refresh] = useState(0)
  const [index, setIndex] = useState<Index | null>()
  useLayoutEffect(() => {
    onBranch?.(index?.current ?? '')
    return () => onBranch?.('')
  }, [index?.current, onBranch])
  const [hidden, setHidden] = useState(false)
  const [changes, setChanges] = useState(false)
  const [flat, setFlat] = useState(false)
  const [search, setSearch] = useState(false)
  const [query, setQuery] = useState('')
  const [results, setResults] = useState<Entry[]>()
  const [expanded, setExpanded] = useState(new Set<string>())
  const [collapsed, setCollapsed] = useState(new Set<string>())
  const [selected, select] = useState('')
  const [error, setError] = useState('')
  const [menu, setMenu] = useState<Menu>()
  const [edit, setEdit] = useState<{ op: Action; row: Entry; value: string }>()
  const [working, setWorking] = useState(false)
  const searchInput = useRef<HTMLInputElement>(null)
  const picker = useRef<HTMLInputElement>(null)
  const enterPending = useRef(false)
  const searchText = search ? query.trim() : ''
  const paths = useMemo(() => Object.keys(index?.changes ?? {}), [index])
  const tree = useMemo(() => hierarchy(paths), [paths])
  const problem = (e: unknown) => setError(String(e))
  const reload = () => refresh((n) => n + 1)
  function showSearch(value: boolean) {
    setSearch(value)
    setQuery('')
    setResults(undefined)
    enterPending.current = false
    if (value) setChanges(false)
  }
  const scrollTo = useRef('')
  useLayoutEffect(() => {
    function locate(event: Event) {
      const link = (event as LocationEvent).detail
      if (link.root !== root) return
      const { path, dir } = link
      showSearch(false)
      setChanges(false)
      if (link.ignored || index?.ignored.some((p) => path === p || path.startsWith(p + '/'))) setHidden(true)
      const ancestors = new Set(expanded)
      for (let p = dir ? path : parent(path); p; p = parent(p)) ancestors.add(p)
      scrollTo.current = path
      setExpanded(ancestors)
      select(path)
      reload()
      if (!dir) {
        openMode(root, path, false, link.line ? link : undefined)
        onOpen(absolute(root, path))
      }
    }
    window.addEventListener('pilite:locate', locate)
    return () => window.removeEventListener('pilite:locate', locate)
  })
  useNotices(root, (n) => {
    switch (n.action) {
      case 'branches':
        setMenu({ x: n.x ?? 0, y: n.y ?? 0, branches: true })
        reload()
        break
      case 'more':
        setMenu({ x: n.x ?? 0, y: n.y ?? 0 })
        break
      case 'changes':
        showSearch(false)
        setChanges(!changes)
        break
      case 'collapse':
        if (changes) setCollapsed(new Set(tree.keys()))
        else {
          setExpanded(new Set())
          showSearch(false)
        }
        break
      case 'search':
        showSearch(!search)
        break
      case 'refresh':
        reload()
        break
    }
  })
  useEffect(() => {
    notify(root, { action: 'state', changes, search, count: paths.length })
  }, [root, changes, search, paths.length])
  useEffect(() => {
    window.addEventListener('focus', reload)
    return () => window.removeEventListener('focus', reload)
  }, [])
  useEffect(() => {
    let alive = true
    request<Index | null>(root, { op: 'index' }).then(
      (value) => {
        if (!alive) return
        setIndex(value)
        if (!value || !Object.keys(value.changes).length) setChanges(false)
      },
      (e) => {
        if (alive) {
          problem(e)
          onIndexError?.(e)
          setIndex(null)
        }
      },
    )
    return () => {
      alive = false
    }
  }, [root, revision])
  const listing = useMemo(
    () => ({ root, ignored: index?.ignored ?? null, hidden, revision }),
    [root, index, hidden, revision],
  )
  useEffect(() => {
    if (!searchText) return
    let alive = true
    const timer = setTimeout(() => {
      request<Entry[]>(root, {
        op: 'list',
        path: '',
        query: searchText,
        hidden,
        ignored: listing.ignored,
      }).then(
        (rows) => {
          if (alive) setResults(rows)
        },
        (e) => {
          if (alive) problem(e)
        },
      )
    }, 185)
    return () => {
      alive = false
      clearTimeout(timer)
    }
  }, [root, searchText, listing, hidden])
  useEffect(() => {
    if (!results || !enterPending.current) return
    enterPending.current = false
    if (results[0]) open(results[0])
  }, [results])
  function open(row: Entry) {
    const { path, dir } = row
    if (dir) {
      if (changes) setCollapsed(toggle(collapsed, path))
      else setExpanded(toggle(expanded, path))
      return
    }
    select(path)
    openMode(root, path, changes || index?.changes[path] === 'D')
    onOpen(absolute(root, path))
  }
  function mention(row: Entry) {
    onMention(row.path + (row.dir ? '/' : ''))
  }
  function begin(op: Action, row: Entry) {
    const value = op === 'folder' ? '' : base(row.path)
    setEdit({ op, row, value })
    setMenu(undefined)
    setError('')
  }
  async function submit() {
    if (!edit || working) return
    const {
      op,
      row: { path },
      value: name,
    } = edit
    const move = op === 'rename' || op === 'recycle'
    setWorking(true)
    try {
      if (move && !canMove(root, path)) throw t('有未保存的修改')
      await request(root, { op, path, name })
      if (move) notify(root, { action: 'removed', path })
      if (op === 'folder') {
        setExpanded(new Set([...expanded, path]))
        showSearch(false)
        setChanges(false)
      }
      setEdit(undefined)
      setError('')
      reload()
    } catch (e) {
      problem(e)
    } finally {
      setWorking(false)
    }
  }
  function pick(folder: boolean) {
    const input = picker.current!
    input.toggleAttribute('webkitdirectory', folder)
    input.value = ''
    input.click()
  }
  async function upload(files: File[]) {
    const created = new Set<string>()
    setWorking(true)
    setError('')
    try {
      for (const file of files) {
        const path = file.webkitRelativePath || file.name
        const parts = path.split('/')
        if (parts.some((n) => n.toLowerCase() === '.git')) continue
        if (file.size > 20 * 1024 * 1024) throw `${file.name} · ${t('文件过大')}`
        let dir = ''
        for (const name of parts.slice(0, -1)) {
          const target = join(dir, name)
          if (!created.has(target)) {
            await request(root, { op: 'folder', path: dir, name })
            created.add(target)
          }
          dir = target
        }
        await request(root, { op: 'upload', path, data: await readData(file) })
      }
    } catch (e) {
      problem(e)
    } finally {
      reload()
      setWorking(false)
    }
  }
  function checkReady() {
    if (!available.current) throw t('请等待当前任务结束，或先停止任务。')
    for (const path of documents.get(root) ?? []) {
      if (!canMove(root, path)) throw t('有未保存的修改')
    }
  }
  async function gitAction(op: 'switchBranch' | 'openWorktree' | 'createWorktree', value: string) {
    if (!index?.top || gitPending || working) return
    setMenu(undefined)
    setError('')
    setGitPending(true)
    const current = index.current
    try {
      checkReady()
      if (op === 'switchBranch') {
        if (paths.length) throw t('工作树有未提交的更改，请先提交或暂存到 stash。')
        const prompt = t('在当前工作树中切换分支？\n{0} → {1}\n{2}').replace(
          /\{(\d)\}/g,
          (_, i) => [current, value, root][Number(i)],
        )
        if (!(await ask(prompt, { title: t('切换分支') }))) return
        checkReady()
        onOpen('')
        // The backend checks HEAD and full status again under the writer lock.
        await request(root, { op, name: value, current })
        select('')
        setExpanded(new Set())
        showSearch(false)
      } else if (onWorktree) {
        const path = await request<string | null>(
          root,
          op === 'openWorktree' ? { op, path: value } : { op, name: value, current },
        )
        if (path) {
          setCreating(false)
          setBranchName('')
          checkReady()
          onWorktree(path)
        }
      }
    } catch (e) {
      problem(e)
    } finally {
      setGitPending(false)
      reload()
    }
  }
  function menuItems({ row, branches }: Menu) {
    if (branches) {
      if (!index) return <strong>{t(index === undefined ? '正在读取…' : '无法读取分支')}</strong>
      const locked = busy || working || gitPending || !index.top
      const occupied = new Map(index.trees.filter((tree) => tree.branch).map((tree) => [tree.branch, tree]))
      const extraTrees = index.trees.filter((tree) =>
        !tree.branch || !Object.hasOwn(index.branches, tree.branch) || occupied.get(tree.branch) !== tree,
      )
      return (
        <>
          <strong className="ws-branches">{t('本地分支和工作树')}</strong>
          {!index.top && <strong>{t('请重新选择项目文件夹')}</strong>}
          {busy && <strong>{t('请等待当前任务结束，或先停止任务。')}</strong>}
          {Object.entries(index.branches)
            .sort(([a], [b]) => Number(b === index.current) - Number(a === index.current))
            .map(([name, track]) => {
              const current = name === index.current,
                tree = occupied.get(name)
              return (
                <button
                  key={name}
                  data-tip={tree ? `${name}\n${tree.path}` : name}
                  className={current ? 'current' : ''}
                  disabled={locked || current || (!!tree && !onWorktree)}
                  onClick={() =>
                    void (tree ? gitAction('openWorktree', tree.path) : gitAction('switchBranch', name))
                  }
                >
                  <Icon name="branch" />
                  <span>{name}</span>
                  <small>{current ? t('当前分支') : tree ? t('打开工作树') : track}</small>
                </button>
              )
            })}
          {!!extraTrees.length && <hr />}
          {extraTrees.map((tree) => (
            <button
              key={tree.path}
              data-tip={tree.path}
              className={tree.current ? 'current' : ''}
              disabled={locked || tree.current || !onWorktree}
              onClick={() => void gitAction('openWorktree', tree.path)}
            >
              <Icon name="folder" />
              <span>{tree.name}</span>
              <small>{tree.path}</small>
            </button>
          ))}
          <hr />
          <button
            disabled={locked || !onWorktree}
            onClick={() => {
              setMenu(undefined)
              setEdit(undefined)
              setError('')
              setCreating(true)
            }}
          >
            <Icon name="folderPlus" size={14} />
            {t('新建分支和工作树…')}
          </button>
        </>
      )
    }
    function item(icon: string, title: string, fn: () => void | Promise<void>, key?: string) {
      return (
        <button
          data-key={key?.toLowerCase()}
          className={icon === 'trash' ? 'ws-danger' : ''}
          onClick={() => {
            setMenu(undefined)
            Promise.resolve().then(fn).catch(problem)
          }}
        >
          <Icon name={icon} size={14} />
          <span>{t(title)}</span>
          {key && <small>{key}</small>}
        </button>
      )
    }
    if (!row)
      return (
        <>
          {item('folderPlus', labels.folder, () => begin('folder', rootRow), 'N')}
          {item('document', '上传文件', () => pick(false))}
          {item('folder', '上传文件夹', () => pick(true))}
          <hr />
          {item('refresh', '刷新文件和工作树', reload)}
          {item('eye', hidden ? '隐藏忽略项' : '显示忽略项', () => setHidden(!hidden))}
        </>
      )
    const full = absolute(root, row.path)
    return (
      <>
        {item('mention', '将路径插入聊天', () => mention(row))}
        {item('copy', '复制绝对路径', () => navigator.clipboard.writeText(full), 'C')}
        {index?.changes[row.path] !== 'D' && (
          <>
            {!row.dir &&
              item('download', labels.copy, async () => {
                if (!canMove(root, row.path)) throw t('请先保存修改，再另存为副本。')
                setError('')
                if (await request<boolean>(root, { op: 'copy', path: row.path })) reload()
              })}
            {item('reveal', '在资源管理器中显示', () => revealItemInDir(full))}
            <hr />
            {item('edit', labels.rename, () => begin('rename', row), 'R')}
            {row.dir && item('folderPlus', labels.folder, () => begin('folder', row), 'N')}
            <hr />
            {item('trash', '删除…', () => begin('recycle', row), 'D')}
          </>
        )}
      </>
    )
  }
  function renderRow(row: Entry, depth: number): ReactNode {
    const { path, dir } = row
    const opened = dir && (changes ? !collapsed.has(path) : expanded.has(path))
    const mark =
      (Object.hasOwn(index?.changes ?? {}, path) ? index?.changes[path] : undefined) ??
      (tree.has(path) && dir ? '•' : '')
    const prefix = (searchText || (changes && flat)) && parent(path)
    return (
      <div key={path}>
        <div
          ref={(node) => {
            if (node && scrollTo.current === path) {
              node.scrollIntoView?.({ block: 'nearest' })
              scrollTo.current = ''
            }
          }}
          className={'ws-row' + (selected === path ? ' selected' : '') + (row.ignored ? ' ignored' : '')}
          style={{ paddingLeft: indent(depth) + 4 }}
          data-tip={path}
          onContextMenu={(e) => {
            e.preventDefault()
            setMenu({ row, x: e.clientX, y: e.clientY })
          }}
        >
          <button
            className="ws-label"
            aria-expanded={dir ? opened : undefined}
            onClick={() => open(row)}
            onKeyDown={(e) => {
              if (e.key === 'F2') begin('rename', row)
              if (e.key === 'Delete') begin('recycle', row)
              if (dir && e.key === (opened ? 'ArrowLeft' : 'ArrowRight')) open(row)
            }}
          >
            <i>{dir && <Icon name={opened ? 'chevDown' : 'chevRight'} size={12} />}</i>
            <Icon name={dir ? (opened ? 'folderOpen' : 'folder') : kind(path)} size={14} />
            {prefix && <small>{prefix}/</small>}
            <span>{base(path)}</span>
            {mark && <b data-mark={mark}>{mark}</b>}
          </button>
          <div className="ws-row-actions">
            <Tool name="mention" label="将路径插入聊天" click={() => mention(row)} />
            <Tool name="more" label="更多操作" click={(e) => setMenu({ row, ...position(e) })} />
          </div>
        </div>
        {opened &&
          (changes ? (
            tree.get(path)?.map((item) => renderRow(item, depth + 1))
          ) : (
            <Directory path={path} listing={listing} depth={depth + 1} render={renderRow} />
          ))}
      </div>
    )
  }
  return (
    <div className="ws-browser">
      <div className="ws-location">
        <span data-tip={root}>{root}</span>
        {index && (
          <button
            data-tip={t('本地分支和工作树')}
            onClick={(e) => {
              setMenu({ ...position(e), branches: true })
              reload()
            }}
          >
            <Icon name="branch" size={12} />
            <span>{index.current}</span>
            {Object.keys(index.branches).length > 1 && <b>{Object.keys(index.branches).length}</b>}
            <Icon name="chevDown" size={10} />
          </button>
        )}
      </div>
      {search && (
        <div className="ws-search">
          <Icon name="search" size={12} />
          <input
            autoFocus
            ref={searchInput}
            placeholder={t('按文件名或路径搜索')}
            value={query}
            onChange={(e) => {
              if (e.target.value.trim() !== searchText) setResults(undefined)
              setQuery(e.target.value)
              enterPending.current = false
            }}
            onKeyDown={(e) => {
              if (e.key === 'Escape') showSearch(false)
              if (e.key === 'Enter' && searchText && !e.nativeEvent.isComposing) {
                if (!results) enterPending.current = true
                else if (results[0]) open(results[0])
              }
            }}
          />
          {query && (
            <Tool
              name="close"
              label="清除搜索"
              click={() => {
                setQuery('')
                setResults(undefined)
                searchInput.current?.focus()
              }}
            />
          )}
        </div>
      )}
      {changes && index && (
        <div className="ws-stats">
          {t('{0} 个文件').replace('{0}', String(paths.length))} <span>+{index.added}</span>
          <span>−{index.deleted}</span>
          <Tool
            name={flat ? 'tree' : 'list'}
            label={flat ? '树形视图' : '列表视图'}
            click={() => setFlat(!flat)}
          />
        </div>
      )}
      <input
        hidden
        type="file"
        multiple
        ref={picker}
        onChange={(e) => void upload(Array.from(e.target.files ?? []))}
      />
      {gitPending && (
        <div className="ws-info" role="status">
          Git…
        </div>
      )}
      {creating && (
        <form
          className="ws-edit ws-create-tree"
          onSubmit={(e) => {
            e.preventDefault()
            void gitAction('createWorktree', branchName)
          }}
          onKeyDown={(e) => {
            if (e.key === 'Escape' && !gitPending) setCreating(false)
          }}
        >
          <label htmlFor="ws-branch-name">{t('新分支名（基于当前提交创建工作树）')}</label>
          <input
            id="ws-branch-name"
            autoFocus
            required
            disabled={gitPending}
            value={branchName}
            onChange={(e) => setBranchName(e.target.value)}
          />
          <button type="button" disabled={gitPending} onClick={() => setCreating(false)}>
            {t('取消')}
          </button>
          <button disabled={busy || working || gitPending || !branchName.trim()}>{t('确定')}</button>
        </form>
      )}
      {working && !edit && <div className="ws-info">{t('正在上传…')}</div>}
      {edit && (
        <form
          className="ws-edit"
          onSubmit={(e) => {
            e.preventDefault()
            void submit()
          }}
          onKeyDown={(e) => {
            if (e.key === 'Escape') setEdit(undefined)
          }}
        >
          {edit.op === 'recycle' ? (
            <span>{t('将“{0}”移入回收站？').replace('{0}', edit.value)}</span>
          ) : (
            <input
              autoFocus
              required
              value={edit.value}
              aria-label={t(labels[edit.op])}
              onFocus={(e) => e.target.select()}
              onChange={(e) => setEdit({ ...edit, value: e.target.value })}
            />
          )}
          <button
            autoFocus={edit.op === 'recycle'}
            type="button"
            disabled={working}
            onClick={() => setEdit(undefined)}
          >
            {t('取消')}
          </button>
          <button disabled={working} className={edit.op === 'recycle' ? 'ws-danger' : ''}>
            {t(labels[edit.op])}
          </button>
        </form>
      )}
      {error && (
        <div className="ws-info ws-danger">
          {t(error)}
          <Tool name="close" label="关闭" click={() => setError('')} />
        </div>
      )}
      <div
        className="ws-files"
        onKeyDown={(e) => {
          if (!['ArrowUp', 'ArrowDown'].includes(e.key)) return
          e.preventDefault()
          const rows = Array.from(e.currentTarget.querySelectorAll<HTMLButtonElement>('.ws-label'))
          rows[rows.indexOf(e.target as HTMLButtonElement) + (e.key === 'ArrowDown' ? 1 : -1)]?.focus()
        }}
      >
        {searchText ? (
          !results ? (
            <div className="ws-info">{t('正在搜索…')}</div>
          ) : results.length ? (
            results.map((row) => renderRow(row, 0))
          ) : (
            <div className="ws-info">{t('没有匹配的文件')}</div>
          )
        ) : changes ? (
          (flat ? paths.map((path) => ({ path, dir: false })) : tree.get(''))?.map((row) => renderRow(row, 0))
        ) : (
          <Directory path="" listing={listing} depth={0} render={renderRow} />
        )}
      </div>
      {menu && (
        <Popup menu={menu} close={() => setMenu(undefined)}>
          {menuItems(menu)}
        </Popup>
      )}
    </div>
  )
}
function Directory({
  path,
  listing,
  depth,
  render,
}: {
  path: string
  listing: { root: string; ignored: string[] | null; hidden: boolean }
  depth: number
  render: (row: Entry, depth: number) => ReactNode
}) {
  const [rows, setRows] = useState<Entry[]>()
  const [error, setError] = useState('')
  useEffect(() => {
    let alive = true
    request<Entry[]>(listing.root, {
      op: 'list',
      path,
      query: '',
      hidden: listing.hidden,
      ignored: listing.ignored,
    }).then(
      (value) => {
        if (alive) {
          setRows(value)
          setError('')
        }
      },
      (e) => {
        if (alive) setError(String(e))
      },
    )
    return () => {
      alive = false
    }
  }, [path, listing])
  if (!error && rows?.length) return rows.map((row) => render(row, depth))
  return (
    <div className="ws-info" style={{ paddingLeft: indent(depth) + 20 }}>
      {t(error || (rows ? '空文件夹' : '正在读取…'))}
    </div>
  )
}
