import { useState } from 'react'
import { Icon } from './Icon'
import { t } from './i18n'
import type { Index } from './Workspace'

export type GitOperation = 'switchBranch' | 'createBranch' | 'openWorktree' | 'createWorktree'

type Props = {
  index: Index
  locked: boolean
  canOpen: boolean
  warning: string
  run: (op: GitOperation, value: string, base?: string, existing?: boolean, open?: boolean) => void
}

export function GitMenu({ index, locked, canOpen, warning, run }: Props) {
  const [trees, setTrees] = useState(false)
  const [creating, setCreating] = useState(false)
  const [query, setQuery] = useState('')
  const [name, setName] = useState('')
  const [base, setBase] = useState('')
  const [existing, setExisting] = useState(false)
  const [selected, setSelected] = useState('')
  const [open, setOpen] = useState(true)
  const branches = Object.keys(index.branches).sort((a, b) => Number(b === index.current) - Number(a === index.current))
  const occupied = new Map(index.trees.map(tree => [tree.branch, tree.path]))
  const free = branches.filter(branch => branch !== index.current && !occupied.has(branch))
  const matches = branches.filter(branch => branch.toLowerCase().includes(query.trim().toLowerCase()))
  const disabled = locked || (trees && !canOpen)
  const title = trees ? t('新建工作树…') : t('新建分支…')
  const target = existing ? selected : name.trim()
  const duplicate = !existing && Object.hasOwn(index.branches, target)
  const invalid = disabled || !target || duplicate || (existing && !free.includes(target))
  function changeTab(next: boolean) {
    setTrees(next)
    setCreating(false)
    setExisting(false)
    setQuery('')
  }
  return (
    <>
      <div className="ws-branches">
        <button aria-pressed={!trees} onClick={() => changeTab(false)}><Icon name="branch" />{t('分支')}</button>
        <button aria-pressed={trees} onClick={() => changeTab(true)}><Icon name="folder" />{t('工作树')}</button>
      </div>
      {warning && <strong>{warning}</strong>}
      {creating ? (
        <form className="ws-git-form" onSubmit={e => {
          e.preventDefault()
          if (!invalid) run(trees ? 'createWorktree' : 'createBranch', target, existing ? undefined : base || undefined, existing, open)
        }}>
          {trees && <select aria-label={t('分支来源')} value={existing ? 'existing' : 'new'} onChange={e => {
            setExisting(e.target.value === 'existing')
            setSelected(free[0] || '')
          }}>
            <option value="new">{t('创建新分支')}</option>
            <option value="existing" disabled={!free.length}>{t('使用已有分支')}</option>
          </select>}
          {existing ? (
            <select aria-label={t('本地分支')} value={selected} onChange={e => setSelected(e.target.value)}>
              {free.map(branch => <option key={branch}>{branch}</option>)}
            </select>
          ) : (
            <>
              <input autoFocus aria-label={t('新分支名')} placeholder={t('新分支名')} value={name} onChange={e => setName(e.target.value)} />
              {duplicate && <small role="alert">{t('分支已存在。')}</small>}
              <label>{t('基于分支')}
                <select value={base} onChange={e => setBase(e.target.value)}>
                  <option value="">{index.current}</option>
                  {branches.filter(branch => branch !== index.current).map(branch => <option key={branch}>{branch}</option>)}
                </select>
              </label>
            </>
          )}
          {trees ? <label><input type="checkbox" checked={open} onChange={e => setOpen(e.target.checked)} />{t('创建后自动打开')}</label>
            : <small>{t('仅创建分支，不切换当前目录中的代码。')}</small>}
          <footer>
            <button type="button" onClick={() => setCreating(false)}>{t('取消')}</button>
            <button disabled={invalid}>{t('创建')}</button>
          </footer>
        </form>
      ) : (
        <>
          {trees ? <strong>{t('每个工作树使用独立目录，可并行开发。')}</strong> : (
            <div className="ws-branch-filter">
              <Icon name="search" />
              <input type="search" aria-label={t('搜索分支…')} placeholder={t('搜索分支…')} value={query} onChange={e => setQuery(e.target.value)} />
            </div>
          )}
          <div className="ws-git-list">
            {trees ? index.trees.map(tree => (
              <button key={tree.path} data-tip={tree.path} disabled={disabled || tree.current}
                className={tree.current ? 'current' : ''} onClick={() => run('openWorktree', tree.path)}>
                <Icon name="folder" />
                <span>{tree.branch || tree.name}<small>{tree.path}</small></span>
                <small>{tree.current ? t('当前工作树') : t('打开工作树')}</small>
              </button>
            )) : matches.map(branch => {
              const current = branch === index.current
              const path = occupied.get(branch)
              return (
                <button key={branch} data-tip={[branch, path || index.branches[branch]].filter(Boolean).join('\n')}
                  className={current ? 'current' : ''} disabled={locked || current || (!!path && !canOpen)}
                  onClick={() => path ? run('openWorktree', path) : run('switchBranch', branch)}>
                  <Icon name="branch" />
                  <span>{branch}</span>
                  <small>{current ? t('当前分支') : path ? t('打开工作树') : t('切换分支')}</small>
                </button>
              )
            })}
            {!trees && !matches.length && <small>{t('没有匹配的分支')}</small>}
          </div>
          <hr />
          <button disabled={disabled} onClick={() => setCreating(true)}><Icon name="plus" />{title}</button>
        </>
      )}
    </>
  )
}
