import { useState } from 'react'
import { ChevronRight, RotateCcw } from 'lucide-react'
import { effortLevels, type ChatRuntime } from './chatRuntime'
import { t } from './i18n'

const labels: Record<string, string> = {
  off: '关闭思考', minimal: '极低', low: '低', medium: '中', high: '高', xhigh: '极高', max: '极致',
}
export const effortName = (level: string) => t(labels[level] || '默认')

export function EffortMenu({ chat, model, levels = effortLevels }: { chat: ChatRuntime; model: string; levels?: string[] }) {
  const [drag, setDrag] = useState<number | null>(null)
  const last = levels.length - 1
  const position = drag ?? Math.max(0, levels.indexOf(chat.view.effort))
  const shown = drag === null ? chat.view.effort : levels[Math.round(drag)]
  const percent = `${100 * position / last}%`
  const selecting = chat.view.menu === 'model'
  function commit(value: number) {
    setDrag(null)
    chat.effort(levels[Math.round(value)])
  }
  return (
    <div className="ch-popup ch-level">
      <header>
        <b>{effortName(shown)}</b>
        <button aria-label={t('恢复默认')} onClick={chat.resetEffort}><RotateCcw size={14} /></button>
      </header>
      <button className="ch-level-model" aria-expanded={selecting} onClick={() => chat.menu(selecting ? 'level' : 'model')}>
        <span className="ch-truncate">{model}</span><ChevronRight size={13} />
      </button>
      <div className="ch-energy" data-max={position === last} data-drag={drag !== null}>
        <div className="ch-fill" style={{ width: `calc(${percent} + 10px)` }} />
        {levels.map(level => <i key={level} />)}
        <b style={{ left: percent }} />
        <input type="range" autoFocus min={0} max={last} step="any" value={position}
          aria-label={t('思考强度')} aria-valuetext={effortName(shown)}
          onPointerDown={e => {
            if (e.button !== 0) return
            setDrag(position)
          }}
          onChange={e => {
            const value = e.currentTarget.valueAsNumber
            if (drag === null) commit(value)
            else setDrag(value)
          }}
          onPointerCancel={() => setDrag(null)}
          onPointerUp={e => { if (drag !== null) commit(e.currentTarget.valueAsNumber) }}
          onKeyDown={e => {
            const keys: Record<string, number> = { ArrowLeft: -1, ArrowDown: -1, ArrowRight: 1, ArrowUp: 1, Home: -last, End: last }
            if (e.key === 'Enter' || e.key === ' ') {
              e.preventDefault()
              if (drag !== null) commit(drag)
            } else if (Object.hasOwn(keys, e.key)) {
              e.preventDefault()
              setDrag(Math.max(0, Math.min(last, position + keys[e.key])))
            }
          }} />
      </div>
      {shown === 'xhigh' && <p>{t('推理更深入，可能消耗更多额度。')}</p>}
    </div>
  )
}
