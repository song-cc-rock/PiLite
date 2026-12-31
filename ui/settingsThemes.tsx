import { type CSSProperties, useId, useLayoutEffect, useRef, useState } from 'react'
import { accents, accentOverride, validColor } from './accent'
import { Check, ChevronDown } from 'lucide-react'
import { t } from './i18n'
import palettes from './palettes.json'
import type { Editor } from './settingsGeneral'

type Palette = keyof typeof palettes
const featured = ['跟随系统', '浅色', '深色'] as const
const others = (Object.keys(palettes) as Palette[]).filter((name) => name !== '浅色' && name !== '深色')

// Draw the shell with the same palette as the app, including the sidebar and composer.
function Sample({ name }: { name: Palette }) {
  const [surface, ink, muted, line, base, paper] = palettes[name]
  const accent = `var(--sample-accent, ${base})`
  return (
    <svg viewBox="0 0 160 70" fill={surface} aria-hidden="true">
      <rect width="160" height="70" />
      <path d="M0 0h44v70H0z" fill={paper} />
      <path d="M44 0v70" stroke={line} strokeWidth=".7" />
      <g fill={muted} opacity=".6">
        <circle cx="8" cy="8" r="1.6" />
        <circle cx="14" cy="8" r="1.6" />
        <circle cx="20" cy="8" r="1.6" />
      </g>
      <rect x="5" y="18" width="34" height="10" rx="3" fill={accent} opacity=".16" />
      <g strokeLinecap="round" strokeWidth="2.6">
        <path d="M10 23h20" stroke={accent} />
        <path d="M10 35h23m-23 9h15m-15 9h19" stroke={muted} opacity=".38" />
        <path d="M57 28h61m-61 7h80m-80 7h47" stroke={ink} opacity=".28" />
      </g>
      <rect x="106" y="9" width="41" height="10" rx="5" fill={accent} />
      <rect x="55" y="51" width="93" height="13" rx="6.5" stroke={line} />
      <circle cx="141" cy="57.5" r="4" fill={accent} />
    </svg>
  )
}

export function ThemeCards({ s, patch }: Pick<Editor, 's' | 'patch'>) {
  const [expanded, expand] = useState(false)
  const id = useId()
  // Keep a saved extra theme visible when the gallery is collapsed.
  const current = !expanded && others.find((name) => name === s.theme)
  function card(name: Palette | '跟随系统') {
    const selected = s.theme === name
    return (
      <button key={name} aria-pressed={selected} onClick={() => patch({ theme: name })}>
        <span className="st-sample">
          {name === '跟随系统' ? <><Sample name="浅色" /><Sample name="深色" /></> : <Sample name={name} />}
        </span>
        <span className="st-theme-name">
          {name === '浅色' ? 'PiLite White' : name === '深色' ? 'PiLite Dark' : t(name)}
          {selected && <Check size={14} strokeWidth={2.5} />}
        </span>
      </button>
    )
  }
  return (
    <div
      className="st-themes"
      role="group"
      aria-label={t('主题')}
      style={{ '--sample-accent': accentOverride(s) } as CSSProperties}
    >
      {featured.map(card)}
      <button
        aria-expanded={expanded}
        aria-controls={id}
        aria-current={!!current}
        data-tip={current ? t('更多主题') : undefined}
        onClick={() => expand(!expanded)}
      >
        {current ? (
          <span className="st-sample"><Sample name={current} /></span>
        ) : (
          <span className="st-sample st-mosaic">
            <Sample name="雾青" /><Sample name="丁香" /><Sample name="余烬" /><Sample name="岩蓝" />
          </span>
        )}
        <span className="st-theme-name">
          {current ? t(current) : t('更多主题')}
          <ChevronDown size={14} />
        </span>
      </button>
      <div id={id} className="st-extra-themes" hidden={!expanded}>
        {expanded && others.map(card)}
      </div>
    </div>
  )
}

export function AccentPicker({ s, patch }: Pick<Editor, 's' | 'patch'>) {
  const id = useId()
  const [draft, setDraft] = useState<string>()
  const custom = validColor(s.customAccent) ? s.customAccent : '#245BCE'
  const selected = accents.find(([key]) => key === (accentOverride(s) ? s.accent : 'default'))!
  const [open, setOpen] = useState(false)
  const trigger = useRef<HTMLButtonElement>(null)
  const list = useRef<HTMLDivElement>(null)
  useLayoutEffect(() => {
    if (!open) return
    const menu = list.current!
    menu.querySelector<HTMLButtonElement>('[aria-selected="true"]')?.focus()
    menu.scrollIntoView?.({ block: 'nearest' })
    function dismiss(e: PointerEvent) {
      if (!menu.parentElement?.contains(e.target as Node)) setOpen(false)
    }
    document.addEventListener('pointerdown', dismiss)
    return () => document.removeEventListener('pointerdown', dismiss)
  }, [open])
  function close() {
    setOpen(false)
    trigger.current?.focus()
  }
  return (
    <div className="st-between st-accent">
      <div>
        <label htmlFor={id}>{t('强调色')}</label>
        <small>{t('用于按钮、选中项和高亮提示。默认使用主题配色。')}</small>
      </div>
      <div className="st-row">
        {selected[0] === 'custom' && (
          <div className="st-custom-color">
            <input
              type="color"
              aria-label={t('自定义强调色')}
              value={custom}
              onChange={(e) => patch({ customAccent: e.target.value.toUpperCase() })}
            />
            <input
              aria-label={t('十六进制颜色')}
              value={draft ?? custom}
              maxLength={7}
              spellCheck={false}
              aria-invalid={draft !== undefined && !validColor(draft)}
              onBlur={() => setDraft(undefined)}
              onKeyDown={(e) => { if (e.key === 'Enter') e.currentTarget.blur() }}
              onChange={(e) => {
                const value = e.target.value.replace(/^([\da-f]{6})$/i, '#$1')
                setDraft(value)
                if (validColor(value)) patch({ customAccent: value.toUpperCase() })
              }}
            />
          </div>
        )}
        <div className="st-accent-select" onBlur={(e) => {
          if (e.relatedTarget && !e.currentTarget.contains(e.relatedTarget)) setOpen(false)
        }}>
          <button
            id={id}
            ref={trigger}
            aria-haspopup="listbox"
            aria-expanded={open}
            aria-controls={open ? id + '-list' : undefined}
            onClick={() => setOpen(!open)}
            onKeyDown={(e) => {
              if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
                e.preventDefault()
                setOpen(true)
              }
            }}
          >
            <span className="st-swatch" />{t(selected[1])}<ChevronDown size={14} />
          </button>
          {open && (
            <div ref={list} id={id + '-list'} role="listbox" aria-label={t('强调色')}
              onKeyDown={(e) => {
                if (e.key === 'Escape') {
                  e.stopPropagation()
                  close()
                  return
                }
                const items = Array.from(e.currentTarget.querySelectorAll('button'))
                const index = items.indexOf(document.activeElement as HTMLButtonElement)
                const next = { ArrowDown: index + 1, ArrowUp: index - 1, Home: 0, End: items.length - 1 }[e.key]
                if (next === undefined) return
                e.preventDefault()
                items[(next + items.length) % items.length].focus()
              }}
            >
              {accents.map(([accent, label, color]) => (
                <button key={accent} role="option" tabIndex={-1} aria-selected={accent === selected[0]}
                  onClick={() => {
                    patch(accent === 'custom' ? { accent, customAccent: custom } : { accent })
                    close()
                  }}
                >
                  <span className="st-swatch" style={{ background: color || (accent === 'custom' ? custom : 'var(--theme-accent)') }} />
                  {t(label)}
                  {accent === selected[0] && <Check size={15} />}
                </button>
              ))}
            </div>
          )}
        </div>
      </div>
    </div>
  )
}
