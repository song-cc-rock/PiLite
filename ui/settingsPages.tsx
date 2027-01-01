import { useEffect, useState } from 'react'
import { Check } from 'lucide-react'
import { openPath, openUrl } from '@tauri-apps/plugin-opener'
import { t } from './i18n'
import { Icon } from './Icon'
import { Segments, Toggle, type Editor } from './settingsGeneral'

const repo = 'https://github.com/song-cc-rock/PiLite'
const build = import.meta.env.DEV ? 'Debug' : 'Release'
import { version as appVersion } from '../package.json'
import { invoke } from '@tauri-apps/api/core'
const version = 'v' + appVersion
const commit: string = import.meta.env.VITE_BUILD_COMMIT
const shortCommit = commit.slice(0, 7)
const buildInfo = commit ? `${build} · ${shortCommit}` : build
const platform = navigator.userAgent.match(/\(([^)]+)\)/)?.[1] || navigator.platform
const runtime = 'Tauri 2 · ' + (navigator.userAgent.match(/(?:Edg|Chrome)\/[^ ]+/)?.[0] || 'WebView')
export const versionInfo = `PiLite ${version} (${buildInfo})\n${platform}\n${runtime}`
export function AboutPage({ notify, s }: Editor) {
  const path = s.configDirectory || ''
  const [copyResult, setCopyResult] = useState<{ ok: boolean }>()
  useEffect(() => {
    if (!copyResult) return
    const timer = window.setTimeout(() => setCopyResult(undefined), copyResult.ok ? 1500 : 3000)
    return () => clearTimeout(timer)
  }, [copyResult])
  async function copy() {
    try {
      await navigator.clipboard.writeText(versionInfo)
      setCopyResult({ ok: true })
    } catch {
      setCopyResult({ ok: false })
    }
  }
  const link = (label: string, suffix: string, title?: string) => (
    <button data-tip={title} onClick={() => openUrl(repo + suffix).catch(() => notify(t('无法打开链接')))}>
      {label}
    </button>
  )
  return (
    <div className="st-scroll st-center">
      <div className="st-about">
        <div className="st-row st-about-heading">
          <img width="54" height="54" src={new URL('../assets/Pi.svg', import.meta.url).href} alt="" />
          <div>
            <div className="st-row">
              <strong>PiLite</strong>
              <code>{version}</code>
            </div>
            {t('基于 Pi 的极简 AI 编程客户端')}
          </div>
          <button
            className="st-about-copy"
            aria-label={copyResult?.ok ? t('已复制') : t('复制版本信息')}
            aria-live="polite"
            onClick={copy}
          >
            {copyResult?.ok ? <Check size={15} color="var(--accent)" /> : <Icon name="copy" size={15} />}
          </button>
          {copyResult?.ok === false && (
            <span className="st-copy-error st-error" role="alert">{t('剪贴板正忙，请重试。')}</span>
          )}
        </div>
        <div className="st-about-info">
          <span>{t('构建')}</span>
          <code style={{ display: 'flex', alignItems: 'center', gap: '1ch' }}>
            {build}
            {commit && <> · {link(shortCommit, `/commit/${commit}`, commit)}</>}
          </code>
          <span>{t('系统平台')}</span>
          <div>{platform}</div>
          <span>{t('运行时')}</span>
          <div>{runtime}</div>
          <span>{t('配置目录')}</span>
          <button
            disabled={!path}
            data-tip={path}
            onClick={() => openPath(path).catch(() => notify(t('无法打开该目录，请检查路径和访问权限。')))}
          >
            {path}
          </button>
          <span>{t('仓库地址')}</span>
          {link(repo, '')}
        </div>
        <div className="st-row">
          {link(t('版本记录'), '/releases')}
          {link(t('反馈问题'), '/issues/new')}
          {link('MIT License', '/blob/main/LICENSE')}
        </div>
        Copyright © 2026 PiLite contributors
      </div>
    </div>
  )
}
export function McpPage() {
  const [mode, setMode] = useState(false)
  return (
    <div className="st-split">
      <div className="st-side">
        <div className="st-choices">
          <button aria-pressed={mode} onClick={() => setMode(true)}>
            <i className="st-dot" data-on />
            <span className="st-fill">{t('代码模式')}</span>
            <small>{t('自动')}</small>
          </button>
          {['项目', '全局'].map((scope) => (
            <small key={scope} style={{ marginTop: 16 }}>
              <b>{t(scope)}</b>
              <br />
              {t('没有服务器')}
            </small>
          ))}
        </div>
        <button className="st-add" disabled>
          {t('＋  添加 MCP')}
        </button>
      </div>
      <div className="st-scroll st-center st-muted">
        {mode ? (
          <div style={{ width: '100%' }}>
            <small>{t('代码模式')}</small>
            <input readOnly value={t('自动')} />
          </div>
        ) : (
          t(
            '还没有 MCP 服务器。全局配置 ~/.pi/agent/mcp.json 和项目配置 .pi/mcp.json 中的服务器会显示在这里。',
          )
        )}
      </div>
    </div>
  )
}

const dayMs = 86400000
const iso = (day: number) => new Date(day).toISOString().slice(0, 10)
const usageOptions = [
  ['showInput', '输入 Token'],
  ['showOutput', '输出 Token'],
  ['showCache', '缓存读取和写入'],
  ['showCost', '估算费用'],
  ['showContext', '上下文占用'],
]
function duration(ms: number) {
  if (!ms) return '—'
  for (const [size, label] of [
    [dayMs, '天'],
    [3600000, '小时'],
    [60000, '分'],
    [1000, '秒'],
    [1, 'ms'],
  ] as const) {
    if (ms >= size) return `${Math.floor(ms / size)} ${t(label)}`
  }
}
export function UsagePage({ s, patch, notify }: Editor) {
  const [activity, load] = useState<{ daily: Record<string, number>; longestTaskMs: number }>()
  useEffect(() => {
    void invoke<NonNullable<typeof activity>>('activity')
      .then(load)
      .catch((e) => notify(String(e)))
  }, [])
  const [mode, setMode] = useState(0)
  const now = new Date(),
    today = Date.UTC(now.getFullYear(), now.getMonth(), now.getDate())
  const [year, setYear] = useState(now.getFullYear())
  const daily: Record<string, number> = activity?.daily || {}
  const dates = Object.keys(daily).sort()
  const years = [...new Set([now.getFullYear(), ...dates.map((d) => +d.slice(0, 4))])].sort((a, b) => b - a)
  const start = Date.UTC(year, 0, 1),
    offset = (new Date(start).getUTCDay() + 6) % 7
  const count = (Date.UTC(year + 1, 0, 1) - start) / dayMs
  const date = (i: number) => iso(start + i * dayMs)
  const weeks = Math.ceil((offset + count) / 7),
    width = 745 / weeks
  const buckets = Array<number>(weeks).fill(0),
    running: number[] = []
  const totals = Array.from({ length: count }, (_, i) => daily[date(i)] || 0)
  for (const [i, v] of totals.entries()) {
    buckets[Math.floor((i + offset) / 7)] += v
    if (start + i * dayMs <= today) running.push((running.at(-1) || 0) + v)
  }
  const peak = Math.max(1, ...totals),
    maxWeek = Math.max(1, ...buckets)
  const tip = (period: string, n: number) => `${period} · ${n.toLocaleString()} Token`
  const shades = [
    'var(--selected)',
    'color-mix(in srgb, var(--accent) 25%, var(--selected))',
    'color-mix(in srgb, var(--accent) 50%, var(--selected))',
    'color-mix(in srgb, var(--accent) 75%, var(--selected))',
    'var(--accent)',
  ]
  let longest = 0,
    current = 0,
    previous = 0
  for (const d of dates) {
    const day = Date.parse(d)
    if (day > today) break
    current = day - previous === dayMs ? current + 1 : 1
    previous = day
    longest = Math.max(longest, current)
  }
  if (today - previous > dayMs) current = 0
  const all = Object.values(daily)
  const overview = [
    ['累计 Token 数', all.reduce((n, v) => n + v, 0).toLocaleString()],
    ['Token 用量峰值', Math.max(0, ...all).toLocaleString()],
    ['最长任务用时', duration(activity?.longestTaskMs ?? 0)],
    ['最长连续天数', `${longest} ${t('天')}`],
    ['当前连续天数', `${current} ${t('天')}`],
  ]
  return (
    <div className="st-scroll">
      <div className="st-usage">
        {dates.length ? (
          <div className="st-overview">
            {overview.map(([label, value]) => (
              <div key={label}>
                <small>{t(label!)}</small>
                <strong>{value}</strong>
              </div>
            ))}
          </div>
        ) : (
          <p className="st-muted">{t('暂无用量记录')}</p>
        )}
        <section className="st-activity">
        <div className="st-row">
          <h3>{t('Token 活动')}</h3>
          {years.length === 1 ? (
            <span className="st-badge">{year}</span>
          ) : (
            <select aria-label={t('年份')} value={year} onChange={(e) => setYear(+e.target.value)}>
              {years.map((y) => <option key={y}>{y}</option>)}
            </select>
          )}
          <span className="st-fill" />
          <Segments active={mode} select={setMode} labels={['每天', '每周', '累计总量'].map((l) => t(l))} />
        </div>
        <svg viewBox="0 0 742 122" style={{ marginTop: 16, width: '100%', display: 'block' }}>
          {Array.from({ length: 12 }, (_, m) => {
            const first = Date.UTC(year, m, 1),
              idx = (first - start) / dayMs
            return (
              <text
                key={m}
                x={mode === 2 ? (idx * 742) / count : Math.floor((idx + offset) / 7) * width}
                y="116"
                fontSize="11"
                fill="var(--muted)"
              >
                {new Date(first).toLocaleString(s.language, { month: 'short', timeZone: 'UTC' })}
              </text>
            )
          })}
          {mode === 0 &&
            Array.from({ length: weeks * 7 }, (_, slot) => {
              const i = slot - offset,
                v = totals[i] || 0
              return (
                <rect
                  key={slot}
                  x={Math.floor(slot / 7) * width}
                  y={(slot % 7) * 14}
                  width={width - 3}
                  height={11}
                  rx={3.5}
                  fill={shades[Math.ceil(4 * Math.sqrt(v / peak))]}
                  role="img"
                  aria-label={i >= 0 && i < count ? tip(date(i), v) : undefined}
                />
              )
            })}
          {mode === 1 &&
            buckets.map((v, w) => {
              const from = w * 7 - offset,
                h = Math.max(3, (96 * v) / maxWeek)
              return (
                <g
                  key={w}
                  role="img"
                  aria-label={tip(
                    `${date(Math.max(0, from)).slice(5)} – ${date(Math.min(count - 1, from + 6)).slice(5)}`,
                    v,
                  )}
                >
                  <rect x={w * width} width={width - 3} height={98} fill="transparent" />
                  <rect
                    x={w * width}
                    y={98 - h}
                    width={width - 3}
                    height={h}
                    rx={3}
                    fill={v ? 'var(--accent)' : 'var(--selected)'}
                  />
                </g>
              )
            })}
          {mode === 2 && (
            <>
              <polyline
                points={
                  '0,98 ' +
                  running
                    .map((n, i) => `${((i + 1) * 742) / count},${98 - (96 * n) / (running.at(-1) || 1)}`)
                    .join(' ')
                }
                fill="none"
                stroke="var(--accent)"
                strokeWidth={2}
              />
              {running.map((n, i) => (
                <rect key={i} x={(i * 742) / count} width={742 / count} height={98} fill="transparent"
                  role="img" aria-label={tip(date(i), n)} />
              ))}
            </>
          )}
        </svg>
        </section>
        <h3>{t('用量显示')}</h3>
        <div className="st-muted" style={{ marginBottom: 8 }}>
          {t('同时控制消息下方和右上角的会话用量。输入 /session 可查看完整统计。')}
        </div>
        <div className="st-usage-options">
          {usageOptions.map(([key, label]) => (
            <Toggle key={key} checked={s[key]} label={t(label)} change={() => patch({ [key]: !s[key] })} />
          ))}
        </div>
      </div>
    </div>
  )
}
