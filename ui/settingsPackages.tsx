import { useEffect, useState } from 'react'
import { invoke } from '@tauri-apps/api/core'
import { ask, open } from '@tauri-apps/plugin-dialog'
import { openUrl } from '@tauri-apps/plugin-opener'
import Markdown from 'react-markdown'
import gfm from 'remark-gfm'
import { Icon } from './Icon'
import { Blocks, Bot, Brain, Cable, CodeXml, GitBranch, Globe, Moon, Palette, ScrollText, Search, Terminal, Wrench, Zap } from 'lucide-react'
import { runtimeTask } from './rpc'
import { t } from './i18n'
import { Toggle, type Editor } from './settingsGeneral'

type Props = Editor & { root: string }
type Skill = { name: string; description: string; file: string; body: string; scope: string }
type Plugin = {
  Name: string
  Version: string
  Description: string
  Author: string
  Root: string
  Extensions: string[]
  Skills: string[]
  Prompts: string[]
  Themes: string[]
  Source: string
  Id: string
  Project: string | null
  Enabled: boolean
}
type Item = Pick<Plugin, 'Name' | 'Version' | 'Description' | 'Author'> & {
  date?: string
  downloads?: number
}
// Registry results do not include artwork. Keep badges local and stable across views.
const packageBadges = [
  [/mcp|adapter|bridge/, Cable, '#0d9488'],
  [/sleep|dream/, Moon, '#8064ce'],
  [/context|memory|compact|brain/, Brain, '#a855b5'],
  [/web|browser|fetch|http/, Globe, '#3280d8'],
  [/search|grep|find/, Search, '#0988ad'],
  [/git|commit|branch/, GitBranch, '#dc6942'],
  [/agent|team|swarm|delegate/, Bot, '#4f73d9'],
  [/theme|color|style/, Palette, '#ce568b'],
  [/prompt|review|plan|doc/, ScrollText, '#bf8328'],
  [/terminal|shell|bash|cli\b/, Terminal, '#528774'],
  [/code|lsp|editor/, CodeXml, '#6970cb'],
  [/tool|utils|debug/, Wrench, '#65809b'],
  [/fast|speed|cache/, Zap, '#d68831'],
] as const
function PackageBadge({ name }: { name: string }) {
  const [, Glyph, color] = packageBadges.find(([pattern]) => pattern.test(name.split('/').pop()!.toLowerCase()))
    ?? [null, Blocks, 'var(--accent)'] as const
  return <span aria-hidden="true" className="st-plugin-badge" style={{ color }}><Glyph size={21} strokeWidth={1.8} /></span>
}
const same = (a: string, b: string) => a.toLowerCase() === b.toLowerCase()
async function discover(root: string, plugins: Plugin[], added: string[]): Promise<Skill[]> {
  const options = {
    plugins: plugins.map(({ Id, Enabled, Project }) => ({ Id, Enabled, Project })),
    skills: { added },
  }
  return JSON.parse(await invoke<string>('runtime_task', { name: 'skills', args: [root], options }))
}
export function SkillsPage({ s, patch, notify, root }: Props) {
  const { added, disabled }: { added: string[]; disabled: string[] } = s.skills
  const [skills, setSkills] = useState<Skill[]>([])
  const [selected, select] = useState('')
  const [loading, setLoading] = useState(true)
  const current = skills.find((x) => x.file === selected) || skills[0]
  const enabled = (x: Skill) => !disabled.some((f) => same(f, x.file))
  useEffect(() => {
    let cancelled = false
    setLoading(true)
    void discover(root, s.plugins, added)
      .then((found) => {
        if (!cancelled) setSkills(found)
      })
      .catch((e) => {
        if (!cancelled) {
          setSkills([])
          notify(String(e))
        }
      })
      .finally(() => {
        if (!cancelled) setLoading(false)
      })
    return () => {
      cancelled = true
    }
  }, [root, s.plugins, added])
  function toggle(items: Skill[], on: boolean) {
    const next = disabled.filter((f) => !items.some((x) => same(f, x.file)))
    if (!on) next.push(...items.map((x) => x.file))
    patch({ skills: { added, disabled: next } })
  }
  async function add() {
    try {
      const file = await open({
        title: t('选择要作为全局技能加载的文件'),
        filters: [{ name: t('技能文件'), extensions: ['md'] }],
      })
      if (!file) return
      const existing = skills.find((x) => same(x.file, file))
      if (existing) return select(existing.file)
      setLoading(true)
      const next = [...new Set([...added, file])]
      const skill = (await discover(root, s.plugins, next)).find((x) => same(x.file, file))
      if (!skill) throw Error(t('请选择带有描述的有效技能文件，并检查名称是否重复。'))
      patch({ skills: { added: next, disabled: disabled.filter((f) => !same(file, f)) } })
      select(skill.file)
      notify('')
    } catch (e) {
      notify(String(e))
    } finally {
      setLoading(false)
    }
  }
  return (
    <div className="st-split">
      <div className="st-side">
        <div className="st-choices">
          {[...new Set(skills.map((x) => x.scope))].map((scope) => {
            const group = skills.filter((x) => x.scope === scope),
              count = group.filter(enabled).length
            return (
              <div key={scope}>
                <div className="st-row st-scope">
                  <strong>{t(scope)}</strong>
                  <small className="st-fill">
                    {count}/{group.length}
                  </small>
                  <Toggle
                    label=""
                    title={t(scope + '技能')}
                    disabled={loading}
                    checked={!!count}
                    change={() => toggle(group, !count)}
                  />
                </div>
                {group.map((x) => (
                  <button key={x.file} aria-pressed={current === x} onClick={() => select(x.file)}>
                    <i className="st-dot" data-on={enabled(x)} />
                    <span>{x.name}</span>
                  </button>
                ))}
              </div>
            )
          })}
        </div>
        <button className="st-add" disabled={loading} onClick={add}>
          {t('＋  添加技能')}
        </button>
      </div>
      <div className="st-scroll st-skill" key={current?.file}>
        {!current ? (
          t(loading ? '正在读取…' : '暂无技能，可通过左下角添加本地技能。')
        ) : (
          <>
            <div className="st-row st-skill-header">
              <Icon name="layers" size={18} />
              <h2>{current.name}</h2>
              <span className="st-badge">{t(current.scope)}</span>
              <div className="st-fill" />
              <Toggle
                label=""
                title={current.name}
                disabled={loading}
                checked={enabled(current)}
                change={() => toggle([current], !enabled(current))}
              />
            </div>
            <div className="st-skill-path" data-tip={current.file}>{current.file}</div>
            <p className="st-description">{current.description}</p>
            <article className="st-guide">
              <Markdown
                remarkPlugins={[gfm]}
                skipHtml
                components={{
                  img: ({ alt }) => <span>{alt}</span>,
                  a: ({ children, href }) => <span data-tip={href}>{children}</span>,
                }}
              >
                {current.body.replace(/^\s*#\s+([^\n]+)\n/, (line, name: string) =>
                  same(name.trim(), current.name) ? '' : line,
                )}
              </Markdown>
            </article>
          </>
        )}
      </div>
    </div>
  )
}

const sections = ['插件市场', '已安装', '可更新', '手动安装']
const categories = ['全部', '扩展', '技能', '提示词', '主题']
const resourceKeys = ['Extensions', 'Skills', 'Prompts', 'Themes'] as const
function LastRun({ id }: { id: string }) {
  const [report, setReport] = useState<{ Tools: string[]; Commands: string[]; Errors: string[] }>()
  useEffect(() => {
    let cancelled = false
    void runtimeTask('plugin_status', [id])
      .then((raw) => {
        const data = JSON.parse(raw)
        if (!cancelled && ['Tools', 'Commands', 'Errors'].every((k) => Array.isArray(data[k])))
          setReport(data)
      })
      .catch(() => {}) // No report until the first connection with tools enabled.
    return () => {
      cancelled = true
    }
  }, [id])
  return report ? (
    <>
      <p>
        {t('工具')} · {report.Tools.join(', ')}
      </p>
      <p>
        {t('命令')} · {report.Commands.join(', ')}
      </p>
      {report.Errors.map((e, i) => (
        <div className="st-error" key={i}>
          {String(e)}
        </div>
      ))}
    </>
  ) : null
}
function later(latest: string, current: string) {
  if (!/^\d+\.\d+\.\d+$/.test(latest)) return false
  const parts = current.split('-')[0].split('.').map(Number)
  for (const [i, v] of latest.split('.').map(Number).entries()) if (v !== parts[i]) return v > parts[i]
  return current.includes('-')
}
export function PluginsPage({ s, root, patch, notify }: Props) {
  const [section, setSection] = useState(0),
    [project, setProject] = useState(false)
  const [query, setQuery] = useState(''),
    [source, setSource] = useState('')
  const [category, setCategory] = useState(0),
    [order, setOrder] = useState(0)
  const [page, setPage] = useState(0),
    [reload, setReload] = useState(0)
  const [data, setData] = useState<Item[]>([]),
    [more, setMore] = useState(false)
  const [detail, setDetail] = useState<Item>()
  const [latest, setLatest] = useState<Record<string, string>>({})
  const [status, setStatus] = useState(''),
    [busy, setBusy] = useState(false)
  const all: Plugin[] = s.plugins
  const task = (name: string, arg: string) =>
    invoke<string>('runtime_task', {
      name,
      args: [arg],
      options: { systemProxy: s.systemProxy, proxyUrl: s.proxyUrl },
    })
  const get = async (path: string) => JSON.parse(await task('registry', path))
  const marketQuery = section === 0 ? query.trim() : ''
  const target = project ? root : null
  const installed = all.filter((p) => same(p.Project || '', target || ''))
  const unpinned = (p: Plugin) => p.Source.startsWith('npm:') && p.Source.lastIndexOf('@') <= 4
  const updates = installed.filter(
    (p) => unpinned(p) && Object.hasOwn(latest, p.Name) && later(latest[p.Name], p.Version),
  )
  function reset() {
    setDetail(undefined)
    setPage(0)
    setStatus('')
  }
  function navigate(i: number) {
    reset()
    setQuery('')
    setSection(i)
  }
  useEffect(() => {
    if (section !== 0 && section !== 2) return
    const controller = new AbortController(),
      signal = controller.signal
    async function load() {
      setStatus(t('正在读取…'))
      if (!section) {
        if (page === 0) setData([])
        const text =
          'keywords:pi-package ' +
          [['', 'extension', 'skill', 'prompt', 'theme'][category], marketQuery].filter(Boolean).join(' ')
        const result = await get(
          `-/v1/search?text=${encodeURIComponent(text)}&size=24&from=${page * 24}` +
            (order === 1 ? '&popularity=1&quality=0&maintenance=0' : ''),
        )
        const rows: Item[] = result.objects
          .filter((r: any) => Array.isArray(r.package?.keywords) && r.package.keywords.includes('pi-package'))
          .map((r: any) => ({
            Name: r.package.name,
            Version: r.package.version,
            Author: r.package.publisher?.username || '',
            Description: r.package.description || '',
            date: r.package.date?.slice(0, 10),
            downloads: r.downloads?.monthly,
          }))
        if (signal.aborted) return
        setData((old) => {
          const previous = page ? old : []
          const seen = new Set(previous.map((item) => item.Name))
          const next = [...previous]
          for (const item of rows) {
            if (!seen.has(item.Name)) next.push(item)
            seen.add(item.Name)
          }
          return next
        })
        const versions = Object.fromEntries(rows.map((item) => [item.Name, item.Version]))
        setLatest((old) => ({ ...old, ...versions }))
        setMore(result.objects.length === 24 && result.total > (page + 1) * 24)
        setStatus('')
      } else {
        const versions: Record<string, string> = Object.create(null)
        let failed = false
        for (const p of installed.filter(unpinned)) {
          if (signal.aborted) return
          try {
            versions[p.Name] = (await get(encodeURIComponent(p.Name) + '/latest')).version
          } catch {
            failed = true
          }
        }
        if (!signal.aborted) {
          setLatest((old) => ({ ...old, ...versions }))
          setStatus(t(failed ? '部分插件检查失败，请重试。' : '仅检查未锁定版本的 npm 插件。'))
        }
      }
    }
    const timer = setTimeout(
      () =>
        load().catch((e) => {
          if (!signal.aborted) setStatus(String(e))
        }),
      250,
    )
    return () => {
      clearTimeout(timer)
      controller.abort()
    }
  }, [section, project, marketQuery, category, order, page, reload, all])
  const confirm = (verb: string, name: string) =>
    ask(
      `${t(verb)} · ${t(project ? '项目' : '全局')}\n${name}\n${target || ''}\n\n${t('扩展可执行本地代码、访问文件和网络，不受工具审批限制。只安装和启用可信来源。')}`,
    )
  async function install(input: string, version?: string, old?: Plugin) {
    const src = input
      .trim()
      .replace(/^https:\/\//i, 'git:https://')
      .replace(/^git:github.com\//i, 'git:https://github.com/')
    const spec = version ? src + '@' + version : src
    if (!(await confirm(old ? '更新' : '安装', spec))) return
    setBusy(true)
    setStatus(t('正在安装插件…'))
    try {
      const plugin: Plugin = JSON.parse(await task('plugins', spec))
      if (
        (version && (plugin.Version !== version || src !== 'npm:' + plugin.Name)) ||
        (old && old.Name !== plugin.Name)
      )
        throw Error(t('插件名称或版本不匹配。'))
      if (installed.some((p) => p !== old && (p.Name === plugin.Name || same(p.Root, plugin.Root))))
        throw Error(t('此范围已安装同名插件。'))
      patch({
        plugins: [
          ...all.filter((p) => p !== old),
          { ...plugin, Enabled: old?.Enabled ?? true, Project: target, Source: src },
        ],
      })
      navigate(1)
      setStatus(t('已安装') + ' · ' + plugin.Name + ' ' + plugin.Version)
    } catch (e) {
      setStatus(String(e))
    } finally {
      setBusy(false)
    }
  }
  async function modify(p: Plugin, remove = false) {
    if (remove && !(await ask(`${t('卸载')} · ${p.Name}\n${p.Source}`))) return
    if (!remove && !p.Enabled && !(await confirm('启用', p.Source))) return
    patch({
      plugins: remove
        ? all.filter((v) => v !== p)
        : all.map((v) => (v === p ? { ...p, Enabled: !v.Enabled } : v)),
    })
    if (remove) reset()
  }
  const entries: Item[] =
    section === 0
      ? [...data]
      : (section === 1 ? installed : updates).filter((p) =>
          (p.Name + ' ' + p.Description).toLowerCase().includes(query.trim().toLowerCase()),
        )
  if (!section && order === 1) entries.sort((a, b) => (b.downloads || 0) - (a.downloads || 0))
  if (!section && order === 2) entries.sort((a, b) => (b.date || '').localeCompare(a.date || ''))
  const nav = (i: number) => (
    <button disabled={busy} aria-pressed={section === i} onClick={() => navigate(i)}>
      <Icon name={['globe', 'layers', 'refresh', 'plus'][i]} size={14} />
      <span className="st-fill">{t(sections[i])}</span>
      {(i === 1 || i === 2) && <span className="st-badge">{i === 1 ? installed.length : updates.length}</span>}
    </button>
  )
  function card(item: Item, index: number) {
    const p = installed.find((v) => v.Name === item.Name)
    const upgrade = p && updates.includes(p)
    return (
      <div className="st-plugin" key={item.Name + index}>
        <div className="st-row">
          <button disabled={busy} className="st-fill" data-tip={item.Name} onClick={() => setDetail(item)}>
            <PackageBadge name={item.Name} />
            <span className="st-plugin-title">
              <b>{item.Name}</b>
              <small>{upgrade ? `${p.Version} → ${latest[p.Name]}` : item.Version}</small>
            </span>
          </button>
          {!p ? (
            <button
              disabled={busy}
              className="st-quiet"
              onClick={() => install('npm:' + item.Name, item.Version)}
            >
              {t('安装')}
            </button>
          ) : (
            <>
              <button disabled={busy} className="st-quiet" onClick={() => modify(p)}>
                {t(p.Enabled ? '禁用' : '启用')}
              </button>
              {upgrade && (
                <button
                  disabled={busy}
                  className="st-primary"
                  onClick={() => install(p.Source, latest[p.Name], p)}
                >
                  {t('更新')}
                </button>
              )}
              {detail && !p.Source.startsWith('npm:') && (
                <button disabled={busy} onClick={() => install(p.Source, undefined, p)}>
                  {t('重新加载')}
                </button>
              )}
              {detail && (
                <button disabled={busy} className="st-danger" onClick={() => modify(p, true)}>
                  {t('卸载')}
                </button>
              )}
            </>
          )}
        </div>
        <div className="st-plugin-summary" data-tip={item.Description}>{item.Description}</div>
        <small>
          {[
            item.Author,
            item.date,
            item.downloads ? '↓ ' + item.downloads.toLocaleString() + ' / ' + t('月') : '',
            p ? t(p.Enabled ? '已启用' : '已禁用') : '',
          ]
            .filter(Boolean)
            .join(' · ')}
        </small>
        {detail && p && (
          <>
            <LastRun key={p.Id} id={p.Id} />
            <code>{p.Source}</code>
            {resourceKeys.map((k, i) => (
              <div key={k}>
                <small>
                  {t(categories[i + 1])} · {p[k].length}
                </small>
                {p[k].map((f) => (
                  <div key={f}>{f}</div>
                ))}
              </div>
            ))}
            <p>{t('终端主题和依赖 TUI 的界面不会在桌面端显示。')}</p>
          </>
        )}
      </div>
    )
  }
  return (
    <div className="st-split">
      <div className="st-side st-categories st-packages">
        <h2>
          <Icon name="plug" size={18} /> Pi Packages
        </h2>
        {nav(0)}
        {nav(1)}
        {nav(2)}
        <div className="st-fill" />
        <hr />
        {nav(3)}
        <button onClick={() => openUrl('https://pi.dev/packages').catch(() => notify(t('无法打开链接')))}>
          pi.dev/packages
          <Icon name="external" size={12} />
        </button>
      </div>
      <div className="st-scroll st-market">
        <div className="st-between st-market-head">
          <h2>{t(sections[section])}</h2>
          <div className="st-segments">
            {['全局', '项目'].map((label, i) => (
              <button
                key={label}
                disabled={busy || (!!i && !root)}
                data-tip={i ? root : undefined}
                aria-pressed={project === !!i}
                onClick={() => {
                  reset()
                  setProject(!!i)
                }}
              >
                {t(label)}
              </button>
            ))}
          </div>
        </div>
        {detail ? (
          <button onClick={reset}>← {t('返回')}</button>
        ) : section === 3 ? (
          <>
            <h3>{t('来源')}</h3>
            <div className="st-row">
              <input
                className="st-fill"
                maxLength={1024}
                value={source}
                onChange={(e) => setSource(e.target.value)}
              />
              <button
                className="st-quiet"
                onClick={async () => {
                  const f = await open({ directory: true })
                  if (f) setSource(f)
                }}
              >
                {t('选择文件夹')}
              </button>
            </div>
            <div className="st-row st-right">
              <button
                disabled={busy || !source.trim()}
                className="st-primary"
                onClick={() => install(source)}
              >
                {t('安装')}
              </button>
            </div>
            <h3>{t('示例')}</h3>
            {[
              'npm:@scope/pi-package@1.0.0',
              'git:https://github.com/user/repo',
              'D:\\Projects\\pi-package',
            ].map((v) => (
              <p className="st-paper" key={v}>
                {v}
              </p>
            ))}
            <small>{t('远程安装需要 npm，Git 来源还需 Git。本地来源只引用原文件，不复制、不删除。')}</small>
          </>
        ) : (
          <div className="st-market-filters">
            <div className="st-row st-market-search">
              <Icon name="search" />
              <input
                className="st-fill"
                aria-label={t('搜索插件…')}
                maxLength={100}
                placeholder={t('搜索插件…')}
                value={query}
                onChange={(e) => {
                  setQuery(e.target.value)
                  setPage(0)
                }}
              />
              <button
                className="st-quiet"
                aria-label={t('刷新')}
                onClick={() => {
                  setPage(0)
                  setReload(reload + 1)
                }}
              >
                <Icon name="refresh" size={14} />
              </button>
            </div>
            {!section && (
              <div className="st-tags">
                {categories.map((label, i) => (
                  <button
                    key={label}
                    aria-pressed={category === i}
                    onClick={() => {
                      setPage(0)
                      setCategory(i)
                    }}
                  >
                    {t(label)}
                  </button>
                ))}
                <span className="st-fill" />
                <button
                  onClick={() => {
                    setPage(0)
                    setOrder((order + 1) % 3)
                  }}
                >
                  {t(['推荐', '月下载量', '最近更新'][order])} ⇅
                </button>
              </div>
            )}
          </div>
        )}
        {status && <p className="st-paper">{status}</p>}
        {detail
          ? card(detail, 0)
          : section !== 3 && (
              <>
                {entries.length ? (
                  <div className="st-plugin-grid">{entries.map(card)}</div>
                ) : (
                  <p>{t(section === 2 ? '暂无可用更新' : '未找到插件')}</p>
                )}
                {!section && more && (
                  <button disabled={busy} onClick={() => setPage(page + 1)}>
                    {t('加载更多')}
                  </button>
                )}
              </>
            )}
      </div>
    </div>
  )
}
