import { useEffect, useState } from 'react'
import { invoke } from '@tauri-apps/api/core'
import { RotateCcw } from 'lucide-react'
import { Icon } from './Icon'
import { t } from './i18n'
import type { Settings } from './types'

export type Editor = {
  s: Settings
  patch: (changes: Partial<Settings>) => void
  notify: (message: string) => void
}
export const tools = ['read', 'grep', 'find', 'ls', 'edit', 'write', 'bash']
export const web = ['web_search', 'web_fetch']
const categories = [
  ['monitor', '外观与语言'],
  ['chat', '对话'],
  ['folder', '存储与清理'],
  ['lightbulb', '通知与提示'],
  ['terminal', '工具与网络'],
]
const palettes = [
  ['浅色', '#FFFFFF', '#245BCE'],
  ['雾青', '#F4F8F7', '#1E6559'],
  ['丁香', '#F8F6FC', '#6A43A8'],
  ['暖沙', '#FAF6EE', '#7A4F10'],
  ['蔷薇', '#FCF7F8', '#914360'],
  ['深色', '#1A1A1A', '#A4C2F4'],
  ['松夜', '#19201F', '#ACCCB7'],
  ['暮紫', '#1E1A24', '#CDB4F0'],
  ['余烬', '#1F1A16', '#E8B27A'],
  ['岩蓝', '#161B26', '#8CCFE0'],
  ['高对比浅色', '#FFFFFF', '#0034A0'],
  ['高对比深色', '#000000', '#FFD60A'],
  ['Zenburn', '#3F3F3F', '#F0DFAF'],
]
export function Toggle({
  label,
  checked,
  change,
  disabled,
  title,
}: {
  label: string
  checked: boolean
  change: () => void
  disabled?: boolean
  title?: string
}) {
  return (
    <button
      type="button"
      role="switch"
      aria-label={title || label}
      aria-checked={checked}
      className="st-switch"
      onClick={change}
      disabled={disabled}
      title={title}
    >
      {label}
      <span />
    </button>
  )
}
export function Segments({
  labels,
  active,
  select,
  tips,
}: {
  labels: string[]
  active: number
  select: (n: number) => void
  tips?: string[]
}) {
  return (
    <div className="st-segments">
      {labels.map((label, i) => (
        <button key={label} aria-pressed={active === i} title={tips && t(tips[i])} onClick={() => select(i)}>
          {label}
        </button>
      ))}
    </div>
  )
}
const sliders = [
  ['faceWeight', '界面字体', '重置界面字体', 100, 600, 100, 400, 'face', '系统默认', '界面字体粗细'],
  [
    'monoWeight',
    '等宽字体',
    '重置等宽字体',
    100,
    600,
    100,
    400,
    'mono',
    '默认 Noto Sans Mono',
    '等宽字体粗细',
  ],
  ['size', '聊天和终端字体大小', '重置字体大小', 12, 24, 1, 14],
  ['width', '聊天内容宽度', '重置聊天内容宽度', 820, 1400, 20, 820],
] as const
function Appearance({ s, patch }: Editor) {
  return (
    <>
      <div className="st-between st-appearance-head">
        <h3>{t('外观')}</h3>
        <div className="st-row">
          <small>{t('语言')}</small>
          <Segments
            labels={['English', '简体中文', '繁體中文']}
            active={['en', 'zh-CN', 'zh-TW'].indexOf(s.language)}
            select={(i) => patch({ language: ['en', 'zh-CN', 'zh-TW'][i] })}
          />
        </div>
      </div>
      <div className="st-colors">
        <button aria-pressed={s.theme === '跟随系统'} onClick={() => patch({ theme: '跟随系统' })}>
          <Icon name="monitor" />
          {t('跟随系统')}
        </button>
        {palettes.map(([name, background, color]) => (
          <button
            key={name}
            aria-pressed={s.theme === name}
            onClick={() => patch({ theme: name })}
          >
            <i style={{ background, color }} />
            {t(name)}
          </button>
        ))}
      </div>
      <hr />
      <h3>{t('字体与排版')}</h3>
      <small style={{ marginBottom: 14 }}>
        {t('填写本机字体名，多个用逗号分隔。代码和终端使用等宽字体，终端字重由系统控制。')}
      </small>
      <div className="st-sliders">
      {sliders.map(([key, label, reset, min, max, step, initial, font, hint, aria]) => {
        const value: number = s[key]
        const family = font && s[font].trim()
        const fallback = font === 'mono' ? 'var(--mono)' : 'var(--ui-font)'
        return (
          <div className="st-slider" key={key}>
            <div className="st-row">
              <span>{t(label)}</span>
              {font && (
                <input
                  aria-label={t(label)}
                  className="st-fill"
                  value={s[font]}
                  placeholder={t(hint)}
                  onChange={(e) => patch({ [font]: e.target.value })}
                  style={{
                    fontFamily: family && !/[:/\\#]/.test(family) ? `${family}, ${fallback}` : fallback,
                    fontWeight: value,
                  }}
                />
              )}
              <small>
                {font
                  ? t(['极细', '特细', '细体', '常规', '中等', '半粗'][value / 100 - 1])
                  : value + 'px'}
              </small>
              <button
                title={t(reset)}
                aria-label={t(reset)}
                onClick={() => patch({ [key]: initial, ...(font ? { [font]: '' } : {}) })}
              >
                <RotateCcw size={12} />
              </button>
            </div>
            <input
              type="range"
              aria-label={t(aria || label)}
              min={min}
              max={max}
              step={step}
              value={value}
              onChange={(e) => patch({ [key]: e.target.valueAsNumber })}
              style={{
                background: `linear-gradient(to right,var(--accent) ${((value - min) / (max - min)) * 100}%,var(--paper) 0)`,
              }}
            />
          </div>
        )
      })}
      </div>
    </>
  )
}
type CacheInfo = { temp: number; webview: number | null; partial: boolean }
function cacheSize(bytes: number) {
  const unit = Math.max(0, Math.min(3, Math.floor(Math.log2(bytes || 1) / 10)))
  return `${(bytes / 1024 ** unit).toFixed(unit ? 1 : 0)} ${['B', 'KB', 'MB', 'GB'][unit]}`
}
function Cache() {
  const [info, setInfo] = useState<CacheInfo>()
  const [busy, setBusy] = useState(true)
  const [message, setMessage] = useState('')
  async function scan(clean: boolean) {
    setBusy(true)
    setMessage(clean ? t('正在清理…') : t('正在读取…'))
    try {
      const result = await invoke<CacheInfo>('cache_info', { clean })
      setInfo(result)
      setMessage(result.partial ? t('部分缓存无法访问，稍后会重试。') : clean ? t('已清理可用缓存。') : '')
    } catch {
      setMessage(t('无法访问缓存，请重试。'))
    } finally {
      setBusy(false)
    }
  }
  useEffect(() => { void scan(false) }, [])
  return (
    <>
      <hr />
      <div className="st-row">
        <h3>{t('缓存占用')}</h3>
        <button title={t('刷新')} disabled={busy} onClick={() => void scan(false)}>
          <Icon name="refresh" size={13} />
        </button>
        <small className="st-fill" aria-live="polite">{message}</small>
        <button className="st-quiet" disabled={busy || !info} onClick={() => void scan(true)}>
          {t('立即清理缓存')}
        </button>
      </div>
      {info && (
        <div className="st-cache-sizes">
          <span>{t('工具临时文件')} <b>{cacheSize(info.temp)}</b></span>
          {info.webview !== null && <span>{t('WebView2 缓存')} <b>{cacheSize(info.webview)}</b></span>}
        </div>
      )}
      <small>{t('退出时自动清理，下次启动时重试。手动清理会跳过使用中的文件，保留会话、工作区和设置。')}</small>
    </>
  )
}
function Storage({ s, patch, notify }: Editor) {
  const base = s.defaultChatDirectory || ''
  const path = s.chatDirectory || base
  async function choose() {
    try {
      const selected = await invoke<string | null>('choose_storage')
      if (!selected) return
      patch({ chatDirectory: selected })
      notify('')
    } catch (err) {
      notify(String(err))
    }
  }
  async function history() {
    try {
      await invoke('open_sessions')
    } catch {
      notify(t('无法打开该目录，请检查路径和访问权限。'))
    }
  }
  return (
    <>
      <div className="st-row">
        <h3 className="st-fill">{t('对话工作目录')}</h3>
        <button onClick={history}>{t('打开历史目录')}</button>
        <button disabled={!s.chatDirectory || path === base} onClick={() => patch({ chatDirectory: '' })}>
          {t('恢复默认')}
        </button>
      </div>
      <div className="st-row">
        <input
          className="st-fill st-mono"
          readOnly
          value={path}
          title={path}
          aria-label={t('对话工作目录')}
        />
        <button className="st-quiet" onClick={choose}>
          <Icon name="folderOpen" size={14} />
          {t('选择文件夹')}
        </button>
      </div>
      <small>
        {t(
          '历史与图片保存在 sessions，独立工作区在 workspaces，工具临时文件在 temp。更改后重启，仅复制历史，原记录和工作区文件留在原处。',
        )}
      </small>
      <hr />
      <div className="st-between">
        <h3>{t('对话自动清理')}</h3>
        <Segments
          labels={['不清理', '7 天', '30 天', '90 天'].map((l) => t(l))}
          active={[0, 7, 30, 90].indexOf(s.retentionDays)}
          select={(i) => patch({ retentionDays: [0, 7, 30, 90][i] })}
        />
      </div>
      <small>
        {t('按最后活动时间将超期会话（含已归档）移入回收站，保留工作区文件。')}
        <br />
        {t('跳过置顶、使用中、运行中或有草稿的会话。')}
      </small>
      <Cache />
    </>
  )
}
export function General(
  props: Editor & { original: Settings; group: number; changeGroup: (i: number) => void },
) {
  const { s, patch, group, changeGroup } = props
  const toggle = (key: string, label: string, disabled = false) => (
    <Toggle label={t(label)} checked={s[key]} disabled={disabled} change={() => patch({ [key]: !s[key] })} />
  )
  const pair = (key: string, label: string, a: string, b: string, tips?: string[]) => (
    <div className="st-between">
      {t(label)}
      <Segments labels={[t(a), t(b)]} tips={tips} active={+s[key]} select={(i) => patch({ [key]: !!i })} />
    </div>
  )
  function buttons(key: 'tools' | 'webTools', items: string[]) {
    return (
      <div className="st-segments st-mono">
        {items.map((tool) => (
          <button
            key={tool}
            aria-pressed={s[key].includes(tool)}
            onClick={() =>
              patch({ [key]: items.filter((k) => (k === tool ? !s[key].includes(k) : s[key].includes(k))) })
            }
          >
            {tool}
          </button>
        ))}
      </div>
    )
  }
  return (
    <div className="st-split">
      <div className="st-side st-categories">
        {categories.map(([icon, name], i) => (
          <button key={name} aria-pressed={group === i} onClick={() => changeGroup(i)}>
            <Icon name={icon} size={14} />
            {t(name)}
          </button>
        ))}
      </div>
      <div className="st-scroll st-general" key={group}>
        <div className="st-basics">
          {group === 0 && <Appearance {...props} />}
          {group === 1 && (
            <>
              <h3>{t('对话')}</h3>
              {toggle('expandSteps', '默认展开对话步骤列表')}
              {toggle('expandThinking', '默认展开思考和工具调用详情')}
              {toggle('selectionMenu', '选中文字时显示操作浮窗')}
              {toggle('manualCompaction', '手动压缩上下文')}
              {pair('ctrlEnter', '发送按键', 'Enter', 'Ctrl + Enter', ['Shift + Enter 换行', 'Enter 换行'])}
              {pair('steerAll', '引导消息 · Pi', '逐条送达', '一次全部送达')}
              {pair('queueWhileBusy', '任务运行时发送', '直接引导', '排队等候', [
                '补充到当前任务的上下文',
                '在当前任务结束后送达',
              ])}
              <hr />
              {pair('filesTab', '侧边栏文件浏览器', '会话下方', '单独标签页')}
            </>
          )}
          {group === 2 && <Storage {...props} />}
          {group === 3 && (
            <>
              <b>{toggle('notifications', '桌面通知')}</b>
              <small>{t('PiLite 在后台时，任务栏图标也会亮起。')}</small>
              {toggle('notifyComplete', '任务完成', !s.notifications)}
              {toggle('notifyInput', '需要输入', !s.notifications)}
              <hr />
              <h3>{t('提示')}</h3>
              {toggle('cacheMiss', '缓存未命中')}
              {toggle('cacheWarm', '缓存预热')}
              {toggle('compactionCost', '压缩费用')}
              {toggle('droppedReasoning', '推理被丢弃')}
            </>
          )}
          {group === 4 && (
            <>
              <h3>{t('内置工具 · Pi')}</h3>
              {buttons('tools', tools)}
              {buttons('webTools', web)}
              <small>{t('搜索词会发送给 FreeSerp。网页获取会直接访问公开网址。')}</small>
              {toggle('usePowerShell', '使用 PowerShell 替代 Bash')}
              <hr />
              <b>{toggle('systemProxy', '网络代理')}</b>
              <input
                className="st-mono"
                id="st-proxy"
                aria-label={t('代理地址')}
                value={s.proxyUrl}
                disabled={!s.systemProxy}
                onChange={(e) => patch({ proxyUrl: e.target.value })}
              />
              <small>{t('留空使用系统代理。关闭后沿用命令行环境。')}</small>
            </>
          )}
        </div>
      </div>
    </div>
  )
}
