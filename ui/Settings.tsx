import { useRef, useState } from 'react'
import type { Settings } from './types'
import { Icon } from './Icon'
import { t } from './i18n'
import { General } from './settingsGeneral'
import { AgentsPage, defaultAgents, validateAgents } from './settingsAgents'
import { AboutPage, McpPage, UsagePage, versionInfo } from './settingsPages'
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
  ['general', 'settings', '常规', '主题和强调色即时预览，字体与排版保存后生效。'],
  ['models', 'chip', '模型', ''],
  ['usage', 'activity', '用量', '按本地日期汇总 PiLite 各项目的用量，包含缓存读取和写入。'],
  ['skills', 'layers', '技能', '技能开关自动保存，重新打开 Pi 会话后生效。'],
  ['agents', 'bot', '子代理', '保存后下次请求生效。子代理继承主会话的工具限制和审批规则，独立消耗 Token。'],
  ['plugins', 'plug', '插件', '插件更改自动保存，下次连接生效。第三方扩展可执行本地代码，请仅安装可信来源。'],
  ['mcp', 'server', 'MCP', '界面预览 · 此版本不会执行操作或更改配置。'],
  ['about', 'info', '关于', ''],
]
type Props = {
  settings: Settings
  initialTab: string
  onSave: (settings: Settings) => void
  onClose: () => void
  onPreview: (settings: Settings) => void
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
export default function SettingsPanel({ settings, initialTab, onSave, onClose, onPreview, root }: Props) {
  const [s, set] = useState<Settings>(() => ({ ...defaultSettings, ...settings }))
  const [tab, setTab] = useState(tabs.some((x) => x[0] === initialTab) ? initialTab : 'general')
  const [group, setGroup] = useState(0)
  const [message, notify] = useState('')
  const [visited, setVisited] = useState([tab])
  const models = useRef<ModelEditor>(null)
  const modelsChanged = useRef(false)
  const [automatic, setAutomatic] = useState<Partial<Settings>>({})
  const hint = tab === 'general' && group ? '' : tabs.find((x) => x[0] === tab)![3]
  function changeTab(next: string) {
    setTab(next)
    notify('')
    if (!visited.includes(next)) setVisited([...visited, next])
  }
  function patch(changes: Partial<Settings>) {
    set((prev) => ({ ...prev, ...changes }))
    if ('theme' in changes || 'accent' in changes || 'customAccent' in changes) {
      const { theme, accent, customAccent } = { ...s, ...changes }
      onPreview({ ...settings, theme, accent, customAccent })
    }
  }
  function autoSave(changes: Partial<Settings>) {
    setAutomatic((prev) => ({ ...prev, ...changes }))
    patch(changes)
  }
  function persist(next: Settings) {
    try {
      if (modelsChanged.current) models.current?.applyTo(next)
    } catch (e) {
      changeTab('models')
      notify((e as Error).message)
      return
    }
    onSave(next)
  }
  function close() {
    onPreview(settings)
    if (Object.keys(automatic).length) persist(structuredClone({ ...settings, ...automatic }))
    else onClose()
  }
  function save() {
    const next = structuredClone(s)
    next.face = next.face.trim()
    next.mono = next.mono.trim()
    next.proxyUrl = next.proxyUrl.trim()
    if (!validProxy(next.proxyUrl)) {
      changeTab('general')
      setGroup(4)
      patch({ systemProxy: true })
      notify(t('请填写 HTTP 或 HTTPS 代理地址，不含账号、密码、路径或参数。'))
      requestAnimationFrame(() => document.getElementById('st-proxy')?.focus())
      return
    }
    try {
      validateAgents(next.subagents, root)
    } catch (e) {
      changeTab('agents')
      notify((e as Error).message)
      return
    }
    persist(next)
  }
  async function copy() {
    try {
      await navigator.clipboard.writeText(versionInfo)
      notify(t('已复制'))
    } catch {
      notify(t('剪贴板正忙，请重试。'))
    }
  }
  const editor = { s, patch, notify }
  const packages = { s, patch: autoSave, notify, root }
  const modelIds =
    models.current?.modelIds() ??
    s.providers
      .flatMap((p: { id: string; models: string[] }) => p.models.map((m) => p.id + '/' + m))
      .filter((id: string) => !s.disabled.includes(id))
  const pages: Record<string, React.ReactNode> = {
    general: (
      <General
        {...editor}
        original={settings}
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
        patch={(changes) => {
          modelsChanged.current = true
          autoSave(changes)
        }}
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
        if (e.key === 'Escape' && !(e.target instanceof HTMLOptionElement)) close()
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
          <button aria-label={t('关闭设置')} onClick={close}>
            <Icon name="close" size={14} />
          </button>
        </div>
        {visited.map((id) => (
          <div className="st-page" key={id} hidden={id !== tab} role="tabpanel">
            {pages[id]}
          </div>
        ))}
        {(tab !== 'models' || message) && (
          <div className="st-footer">
            <span role="status" className="st-fill">
              {message || t(hint)}
            </span>
            {['general', 'usage', 'agents'].includes(tab) && (
              <button className="st-primary" onClick={save}>
                {t('保存')}
              </button>
            )}
            {tab === 'about' && (
              <button className="st-quiet" onClick={copy}>
                <Icon name="copy" size={14} />
                {t('复制版本信息')}
              </button>
            )}
          </div>
        )}
      </div>
    </div>
  )
}
