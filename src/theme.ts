import palettes from './palettes.json'
import type { Settings } from './types'
const dark = matchMedia('(prefers-color-scheme: dark)')
export function apply(s: Settings) {
  const el = document.documentElement,
    css = el.style
  el.lang = s.language
  const p = palettes[s.theme as keyof typeof palettes] || palettes[dark.matches ? '深色' : '浅色']
  const night = parseInt(p[0].slice(3, 5), 16) < parseInt(p[1].slice(3, 5), 16)
  css.colorScheme = night ? 'dark' : 'light'
  const colors = {
    surface: p[0],
    ink: p[1],
    muted: p[2],
    line: p[3],
    accent: p[4],
    paper: p[5],
    'on-accent': night ? 'black' : 'white',
    success: night ? '#90D9AB' : '#126331',
    danger: night ? '#FFA19B' : '#B32323',
    warning: night ? '#FFB670' : '#A84B08',
  }
  for (const [key, value] of Object.entries(colors)) css.setProperty('--' + key, value)
  css.setProperty('--mono', [s.mono, 'Noto Sans Mono', 'monospace'].filter(Boolean).join(','))
  css.setProperty('--chat-width', s.width + 'px')
  css.setProperty('--chat-size', s.size + 'px')
  css.setProperty('--mono-weight', String(s.monoWeight))
  css.fontFamily = [s.face, 'Segoe UI', 'Microsoft YaHei UI', 'PingFang SC', 'sans-serif']
    .filter(Boolean)
    .join(',')
  css.fontWeight = String(s.faceWeight)
  const update = () => apply(s)
  dark.onchange = update
}
