import { useRef, useState } from 'react'
import { invoke } from '@tauri-apps/api/core'
import { Icon } from './Icon'
import { t } from './i18n'
import { byPin, projectName, type Project } from './Sidebar'

export type ProjectPickerProps = {
  projects: Project[]
  root: string
  select: (root: string) => void
  report: (error: unknown) => void
}

export function ProjectPicker({ projects, root, select, report, toolbar }: ProjectPickerProps & { toolbar?: boolean }) {
  const [open, show] = useState(false),
    [query, search] = useState('')
  const trigger = useRef<HTMLButtonElement>(null)
  const needle = query.trim().toLowerCase()
  const rows = open
    ? projects.filter((p) => (projectName(p) + ' ' + p.root).toLowerCase().includes(needle)).sort(byPin)
    : []
  const current = projects.find((x) => x.root === root)
  function choose(path: string) {
    show(false)
    search('')
    select(path)
  }
  async function browse() {
    const path = await invoke<string | null>('choose_project')
    if (path) choose(path)
  }
  return (
    <>
      <button
        ref={trigger}
        className={toolbar ? 'mac-project' : 'pill'}
        data-tip={current?.root}
        aria-expanded={open}
        onClick={() => {
          search('')
          show(!open)
        }}
      >
        <Icon name="folder" size={toolbar ? 16 : 14} />
        <span>{current ? projectName(current) : t('选择项目')}</span>
        <Icon name="chevDown" size={toolbar ? 12 : 10} />
      </button>
      {open && (
        <>
          <div className="dismiss" onPointerDown={() => show(false)} />
          <div
            className="shell-menu picker"
            onKeyDown={(e) => {
              if (e.nativeEvent.isComposing) return
              if (e.key === 'Escape') {
                e.preventDefault()
                e.stopPropagation()
                show(false)
                trigger.current?.focus()
                return
              }
              const options = [...e.currentTarget.querySelectorAll<HTMLElement>('input,button')]
              if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
                e.preventDefault()
                const index = options.indexOf(e.target as HTMLElement)
                options[(index + (e.key === 'ArrowUp' ? -1 : 1) + options.length) % options.length]?.focus()
              }
              if (e.key === 'Enter' && e.target === options[0]) {
                e.preventDefault()
                options[1]?.click()
              }
            }}
          >
            <label>
              <Icon name="search" />
              <input
                autoFocus
                value={query}
                placeholder={t('搜索项目')}
                onChange={(e) => search(e.target.value)}
              />
            </label>
            <hr />
            {rows.map((p) => (
              <button key={p.root} data-tip={p.root} onClick={() => choose(p.root)}>
                <Icon name="folder" />
                {projectName(p)}
                {root === p.root && ' ✓'}
              </button>
            ))}
            {!!rows.length && <hr />}
            <button onClick={() => void browse().catch(report)}>
              <Icon name="plus" />
              {t('打开项目…')}
            </button>
            <button onClick={() => choose('')}>
              <Icon name="close" />
              {t('不在项目中工作')}
            </button>
          </div>
        </>
      )}
    </>
  )
}
