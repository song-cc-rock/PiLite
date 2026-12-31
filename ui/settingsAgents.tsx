import { useEffect, useState } from 'react'
import { t } from './i18n'
import { providerModels, readCatalog } from './settingsModels'
import { Toggle, tools, web, type Editor } from './settingsGeneral'

type Role = {
  id: string
  name: string
  description: string
  prompt: string
  model: string
  effort: string
  enabled: boolean
  tools: string[]
}
type Config = { enabled: boolean; limit: number; roles: Role[] }
type Agents = { global: Config; projects: Record<string, Config> }
const roleDefaults = { model: '', effort: '', enabled: true, tools: tools.slice(0, 4) }
export const defaultAgents: Agents = {
  projects: {},
  global: {
    enabled: false,
    limit: 3,
    roles: [
      {
        ...roleDefaults,
        id: 'explore',
        name: 'Explore',
        description: '只读检查代码库。',
        prompt: '查找与问题有关的代码，列出文件路径、关键符号和具体发现。不要修改文件。',
      },
      {
        ...roleDefaults,
        id: 'general-purpose',
        name: 'General Purpose',
        description: '执行独立的开发任务。',
        prompt: '按任务范围完成修改并运行必要检查，汇报结果与尚未验证的部分。',
        tools,
      },
      {
        ...roleDefaults,
        id: 'plan',
        name: 'Plan',
        description: '分析需求，制定实施计划。',
        prompt: '检查现有实现，梳理依赖、变更步骤和验收条件。不要修改文件。',
      },
    ],
  },
}
export function validateAgents(draft: Agents, root: string) {
  for (const config of [draft.global, draft.projects[root.toUpperCase()]]) {
    if (!config) continue
    const ids = new Set<string>()
    for (const role of config.roles) {
      role.id = role.id.trim()
      role.name = role.name.trim()
      role.description = role.description.trim()
      role.prompt = role.prompt.trim()
      if (
        !/^[a-z][a-z0-9-]{0,39}$/.test(role.id) ||
        ids.has(role.id) ||
        !role.name ||
        !role.description ||
        !role.prompt
      )
        throw Error(
          role.id +
            ' · ' +
            t('请填写名称、描述和系统指令，ID 须为唯一的小写英文、数字或连字符，以字母开头。'),
        )
      ids.add(role.id)
    }
    const roles = config.roles.filter((r) => r.enabled)
    if (config.enabled && !roles.length) throw Error(t('请至少启用一个子代理。'))
    if (
      config.limit < 1 ||
      config.limit > 10 ||
      JSON.stringify({ ...config, roles, disabledModels: [] }).length > 28000
    )
      throw Error(t('并发数须为 1–10，子代理配置不能超过 28000 字符。'))
  }
}
export function AgentsPage({ s, root, patch, models }: Editor & { root: string; models: string[] }) {
  const [index, setIndex] = useState(0)
  // This page may be opened before ModelsPage has ever mounted.
  const [choices, setChoices] = useState<string[]>()
  useEffect(() => {
    let cancelled = false
    setChoices(undefined)
    void readCatalog(s, s.providers)
      .then((catalog) => {
        if (!cancelled)
          setChoices(
            s.providers.flatMap((p: Parameters<typeof providerModels>[0]) =>
              providerModels(p, catalog).map((m) => m.Id),
            ),
          )
      })
      .catch(() => {}) // Retain the configured model and custom choices offline.
    return () => {
      cancelled = true
    }
  }, [s.providers, s.importPi])
  const draft: Agents = s.subagents
  const key = root.toUpperCase()
  const project = draft.projects[key]
  const current = project || draft.global
  const role = current.roles[index],
    locked = index < 3
  function update(changes: Partial<Config>) {
    const config = { ...current, ...changes }
    patch({
      subagents: project
        ? { ...draft, projects: { ...draft.projects, [key]: config } }
        : { ...draft, global: config },
    })
  }
  function change(changes: Partial<Role>) {
    update({ roles: current.roles.map((r, i) => (i === index ? { ...r, ...changes } : r)) })
  }
  function scope() {
    const projects = { ...draft.projects }
    if (project) delete projects[key]
    else projects[key] = structuredClone(draft.global)
    setIndex(0)
    patch({ subagents: { ...draft, projects } })
  }
  function add(copy: boolean) {
    let n = 1
    while (current.roles.some((r) => r.id === `agent-${n}`)) n++
    const id = `agent-${n}`
    const next = copy
      ? {
          ...role,
          id,
          name: role.name + ' ' + n,
          description: text(role.description),
          prompt: text(role.prompt),
        }
      : { ...roleDefaults, id, name: id, description: '', prompt: '' }
    setIndex(current.roles.length)
    update({ roles: [...current.roles, next] })
  }
  const text = (v: string) => (locked ? t(v) : v)
  const select = (label: string, k: 'model' | 'effort', options: string[]) => (
    <label>
      {t(label)}
      <select value={role[k]} onChange={(e) => change({ [k]: e.target.value })}>
        <option value="">{t('默认')}</option>
        {[...new Set([...options, role[k]])].filter(Boolean).map((v) => (
          <option key={v}>{v}</option>
        ))}
      </select>
    </label>
  )
  const field = (label: string, k: 'id' | 'name' | 'description') => (
    <label>
      {t(label)}
      <input
        value={k === 'description' ? text(role[k]) : role[k]}
        maxLength={240}
        readOnly={locked}
        onChange={(e) => change({ [k]: e.target.value })}
      />
    </label>
  )
  return (
    <div className="st-col">
      <div className="st-toolbar">
        <Toggle
          checked={current.enabled}
          label={`${t(project ? '项目' : '全局')} · ${t('启用 PiLite 内置子代理')}`}
          title={project ? root : undefined}
          change={() => update({ enabled: !current.enabled })}
        />
        {key && <button onClick={scope}>{t(project ? '恢复全局配置' : '为此项目单独配置')}</button>}
        {t('并发子代理数')}
        <select aria-label={t('并发子代理数')} value={current.limit} onChange={(e) => update({ limit: +e.target.value })}>
          {Array.from({ length: 10 }, (_, i) => (
            <option key={i}>{i + 1}</option>
          ))}
        </select>
      </div>
      <div className="st-split">
        <div className="st-side" style={{ width: 218 }}>
          <div className="st-choices">
            {current.roles.map((r, i) => (
              <div key={i}>
                {(i === 0 || i === 3) && <small>{t(i ? '自定义' : '内置')}</small>}
                <button aria-pressed={i === index} onClick={() => setIndex(i)}>
                  <i className="st-dot" data-on={r.enabled} />
                  <span>{r.name}</span>
                </button>
              </div>
            ))}
          </div>
          <button className="st-add" onClick={() => add(false)}>
            {t('＋  新建子代理')}
          </button>
        </div>
        <div className="st-scroll st-form" key={index}>
          <div className="st-row st-right">
            {!locked && (
              <button
                onClick={() => {
                  setIndex(0)
                  update({ roles: current.roles.filter((r) => r !== role) })
                }}
              >
                {t('删除')}
              </button>
            )}
            <button onClick={() => add(true)}>{t('创建副本')}</button>
            <Toggle
              label={t('启用')}
              checked={role.enabled}
              change={() => change({ enabled: !role.enabled })}
            />
          </div>
          <div className="st-pair">
            {field('子代理 ID', 'id')}
            {field('显示名称', 'name')}
          </div>
          {field('描述', 'description')}
          <label>
            {t('系统指令')}
            <textarea
              maxLength={8000}
              readOnly={locked}
              value={text(role.prompt)}
              onChange={(e) => change({ prompt: e.target.value })}
            />
          </label>
          <div className="st-pair">
            {select(
              '模型',
              'model',
              (choices ?? models).filter((id) => !s.disabled.includes(id)),
            )}
            {select('思考强度', 'effort', ['off', 'minimal', 'low', 'medium', 'high', 'xhigh'])}
          </div>
          <small>{t('工具')}</small>
          <div className="st-checks">
            {[...tools, ...web].map((tool, i) => (
              <label key={tool}>
                <input
                  type="checkbox"
                  checked={role.tools.includes(tool)}
                  disabled={i >= 4 && ['explore', 'plan'].includes(role.id)}
                  onChange={(e) =>
                    change({
                      tools: e.target.checked ? [...role.tools, tool] : role.tools.filter((x) => x !== tool),
                    })
                  }
                />
                {tool}
              </label>
            ))}
          </div>
        </div>
      </div>
    </div>
  )
}
