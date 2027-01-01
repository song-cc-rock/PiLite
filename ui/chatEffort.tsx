import { useLayoutEffect, useRef, useState, type PointerEvent } from 'react'
import { CircleOff, RotateCcw } from 'lucide-react'
import { effortLevels, type ChatRuntime } from './chatRuntime'
import { t } from './i18n'

const labels: Record<string, [string, string]> = {
  off: ['关闭思考', '直接回答，不启用额外推理。'],
  minimal: ['极简', '适合简单问答和格式调整。'],
  low: ['轻度', '适合日常任务和小范围修改。'],
  medium: ['均衡', '兼顾响应速度与推理深度。'],
  high: ['深度', '适合复杂编程和多步骤调试。'],
  xhigh: ['超深', '适合架构设计和深入分析。'],
  max: ['极致', '优先推理深度，可能需要更长时间。'],
}
export const effortName = (level: string) => t(labels[level]?.[0] || '默认')

export function EffortIcon({ level }: { level: string }) {
  if (level === 'off') return <CircleOff size={14} aria-hidden="true" />
  return <svg viewBox="0 0 18 16" aria-hidden="true" className="ch-effort-icon">
    {effortLevels.slice(1).map((key, i) => (
      <rect key={key} x={i * 3} y={12 - i * 2} width="2" height={3 + i * 2} rx="1"
        fill="currentColor" opacity={!level || i < effortLevels.indexOf(level) ? 1 : 0.24} />
    ))}
  </svg>
}

export function EffortMenu({ chat, levels = effortLevels }: { chat: ChatRuntime; levels?: string[] }) {
  const [preview, setPreview] = useState('')
  const dragging = useRef(false)
  const slider = useRef<HTMLDivElement>(null)
  useLayoutEffect(() => { slider.current?.focus({ preventScroll: true }) }, [])
  const current = chat.view.effort
  const shown = preview || current
  const index = levels.indexOf(shown)
  function at(e: PointerEvent<HTMLDivElement>) {
    const rect = e.currentTarget.getBoundingClientRect()
    const i = Math.floor(((e.clientX - rect.left) / rect.width) * levels.length)
    return levels[Math.max(0, Math.min(levels.length - 1, i))]
  }
  return (
    <div className="ch-popup ch-level">
      <header>
        <b>{t('思考强度')}</b>
        <button onClick={chat.resetEffort}><RotateCcw size={12} />{t('恢复默认')}</button>
      </header>
      <div className="ch-effort-name">
        <EffortIcon level={shown} />{effortName(shown)}<code>{shown}</code>
      </div>
      <div className="ch-energy" role="slider" tabIndex={0} ref={slider}
        aria-label={t('思考强度')} aria-valuemin={0} aria-valuemax={levels.length - 1}
        aria-valuenow={Math.max(0, index)} aria-valuetext={effortName(shown)}
        onPointerDown={e => {
          if (e.button !== 0) return
          dragging.current = true
          e.currentTarget.setPointerCapture?.(e.pointerId)
          setPreview(at(e))
        }}
        onPointerMove={e => setPreview(at(e))}
        onPointerLeave={() => { if (!dragging.current) setPreview('') }}
        onPointerCancel={() => { dragging.current = false; setPreview('') }}
        onPointerUp={e => {
          if (!dragging.current) return
          dragging.current = false
          chat.effort(at(e))
        }}
        onKeyDown={e => {
          const keys: Record<string, number> = { ArrowLeft: index - 1, ArrowDown: index - 1, ArrowRight: index + 1, ArrowUp: index + 1, Home: 0, End: levels.length - 1 }
          if (Object.hasOwn(keys, e.key)) {
            e.preventDefault()
            setPreview(levels[Math.max(0, Math.min(levels.length - 1, keys[e.key]))])
          } else if (e.key === 'Enter' || e.key === ' ') {
            e.preventDefault()
            if (shown) chat.effort(shown)
          }
        }}>
        {levels.map((level, i) => <span key={level} data-level={level} data-filled={level === 'off' ? shown === level : i <= index}>
          {level === 'off' && <CircleOff size={15} />}
        </span>)}
      </div>
      <div className="ch-energy-scale"><span>{t('更快响应')}</span><span>{t('更深推理')}</span></div>
      <p>{t(labels[shown]?.[1] || '使用模型的默认思考强度。')}</p>
    </div>
  )
}
