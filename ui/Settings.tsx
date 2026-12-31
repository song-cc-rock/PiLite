import { useRef, useState } from 'react'
import type { Settings } from './types'
import { Icon } from './Icon'
import { t } from './i18n'
import { General } from './settingsGeneral'
import { AgentsPage, defaultAgents, validateAgents } from './settingsAgents'
import { AboutPage, McpPage, UsagePage } from './settingsPages'
import { ModelsPage, type ModelEditor } from './settingsModels'
import { PluginsPage, SkillsPage } from './settingsPackages'
import './settings.css'

export const defaultSettings: Settings = {
  theme: '跟随系统',
  accent: 'default',
  customAccent: '#245BCE',
  language: 'zh-CN',
  face: '',
  faceWeight: 400,
  mono: '',
  monoWeight: 400,
  size: 14,
  width: 820,
  chatDirectory: '',
  sessionDirectory: null,
  retentionDays: 0,
  defaultProvider: '',
  defaultModel: null,
  importPi: false,
  providers: [],
  disabled: [],
  windows: {},
  systemProxy: true,
  proxyUrl: '',
  ctrlEnter: false,
  queueWhileBusy: false,
  autoCompaction: null,
  manualCompaction: false,
  expandSteps: false,
  expandThinking: false,
  selectionMenu: false,
  showInput: false,
  showOutput: false,
  showCache: false,
  showCost: false,
  showContext: false,
  steerAll: false,
  followAll: false,
  cacheMiss: false,
  cacheWarm: false,
  compactionCost: false,
  droppedReasoning: false,
  filesTab: false,
  filesHeight: null,
  tools: ['read', 'edit', 'write', 'bash'],
  webTools: ['web_search', 'web_fetch'],
  subagents: defaultAgents,
  usePowerShell: false,
  notifications: false,
  notifyComplete: true,
  notifyInput: true,
  skills: { added: [], disabled: [] },
  plugins: [],
}
const tabs = [
  ['general', 'settings', '常规', ''],
  ['models', 'chip', '模型', ''],
  ['usage', 'activity', '用量', '按本地日期汇总 PiLite 各项目的用量，包含缓存读取和写入。'],
  ['skills', 'layers', '技能', '技能开关自动保存，重新打开 Pi 会话后生效。'],
  ['agents', 'bot', '子代理', '下次请求生效。子代理继承主会话的工具限制和审批规则，独立消耗 Token。'],
  ['plugins', 'plug', '插件', '插件更改自动保存，下次连接生效。第三方扩展可执行本地代码，请仅安装可信来源。'],
  ['mcp', 'server', 'MCP', '界面预览 · 此版本不会执行操作或更改配置。'],
  ['about', 'info', '关于', ''],
]
type Props = {
  settings: Settings
  initialTab: string
  onSave: (settings: Settings) => void
  onClose: () => void
  root: string
}
function validProxy(proxy: string) {
  if (!proxy) return true
  if (!/^https?:\/\/[^\s@?#/\\]+\/*$/i.test(proxy)) return false
  try {
    return new URL(proxy).port !== '0'
  } catch {
    return false
  }
}
export default function SettingsPanel({ settings, initialTab, onSave, onClose, root }: Props) {
  const [s, set] = useState<Settings>(() => ({ ...defaultSettings, ...settings }))
  const [tab, setTab] = useState(tabs.some((x) => x[0] === initialTab) ? initialTab : 'general')
  const [group, setGroup] = useState(0)
  const [message, notify] = useState('')
  const [visited, setVisited] = useState([tab])
  const models = useRef<ModelEditor>(null)
  const accepted = useRef(s)
  const hint = tabs.find((x) => x[0] === tab)![3]
  function changeTab(next: string) {
    setTab(next)
    notify('')
    if (!visited.includes(next)) setVisited([...visited, next])
  }
  function patch(changes: Partial<Settings>, modelChange = false) {
    // Keep incomplete input editable without leaking it into unrelated saves.
    set((prev) => ({ ...prev, ...changes }))
    const next = { ...accepted.current, ...changes }
    next.face = next.face.trim()
    next.mono = next.mono.trim()
    next.proxyUrl = next.proxyUrl.trim()
    try {
      if ('proxyUrl' in changes && !validProxy(next.proxyUrl))
        throw Error(t('请填写 HTTP 或 HTTPS 代理地址，不含账号、密码、路径或参数。'))
      if (changes.subagents) {
        next.subagents = structuredClone(changes.subagents)
        validateAgents(next.subagents, root)
      }
      if (modelChange) {
        next.windows = { ...next.windows }
        models.current?.applyTo(next)
        set((prev) => ({ ...prev, defaultProvider: next.defaultProvider, defaultModel: next.defaultModel }))
      }
    } catch (e) {
      notify((e as Error).message)
      return
    }
    notify('')
    accepted.current = next
    onSave(next)
  }
  const editor = { s, patch, notify }
  const packages = { ...editor, root }
  const modelIds =
    models.current?.modelIds() ??
    s.providers
      .flatMap((p: { id: string; models: string[] }) => p.models.map((m) => p.id + '/' + m))
      .filter((id: string) => !s.disabled.includes(id))
  const pages: Record<string, React.ReactNode> = {
    general: (
      <General
        {...editor}
        group={group}
        changeGroup={(i) => {
          setGroup(i)
          notify('')
        }}
      />
    ),
    models: (
      <ModelsPage
        {...editor}
        ref={models}
        patch={(changes) => patch(changes, true)}
      />
    ),
    usage: <UsagePage {...editor} />,
    skills: <SkillsPage {...packages} />,
    agents: <AgentsPage {...editor} root={root} models={modelIds} />,
    plugins: <PluginsPage {...packages} />,
    mcp: <McpPage />,
    about: <AboutPage {...editor} />,
  }
  return (
    <div
      className="st-overlay"
      data-tauri-drag-region
      onKeyDown={(e) => {
        e.stopPropagation()
        // With base-select, Escape bubbles from the active option before the picker closes.
        if (e.key === 'Escape' && !(e.target instanceof HTMLOptionElement)) onClose()
      }}
    >
      <div role="dialog" aria-modal="true" aria-label={t('设置')} className="st-panel">
        <div className="st-header">
          <strong>{t('设置')}</strong>
          <div className="st-tabs" role="tablist">
            {tabs.map(([id, icon, label]) => (
              <button
                role="tab"
                autoFocus={initialTab === id}
                key={id}
                aria-selected={tab === id}
                onClick={() => changeTab(id)}
              >
                <Icon name={icon} size={14} />
                {t(label)}
              </button>
            ))}
          </div>
          <button aria-label={t('关闭设置')} onClick={onClose}>
            <Icon name="close" size={14} />
          </button>
        </div>
        {(message || hint) && <div className="st-status" role="status">{message || t(hint)}</div>}
        {visited.map((id) => (
          <div className="st-page" key={id} hidden={id !== tab} role="tabpanel">
            {pages[id]}
          </div>
        ))}
      </div>
    </div>
  )
}
