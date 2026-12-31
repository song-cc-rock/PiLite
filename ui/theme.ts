import palettes from './palettes.json'
import { accentColors, accentOverride } from './accent'
import type { Settings } from './types'
const dark = matchMedia('(prefers-color-scheme: dark)')
export function apply(s: Settings) {
  const el = document.documentElement,
    css = el.style
  el.lang = s.language
  const p = Object.hasOwn(palettes, s.theme)
    ? palettes[s.theme as keyof typeof palettes]
    : palettes[dark.matches ? '深色' : '浅色']
  const night = parseInt(p[0].slice(3, 5), 16) < parseInt(p[1].slice(3, 5), 16)
  css.colorScheme = night ? 'dark' : 'light'
  const colors = {
    surface: p[0],
    ink: p[1],
    muted: p[2],
    line: p[3],
    paper: p[5],
    ...accentColors(p, accentOverride(s)),
    success: night ? '#90D9AB' : '#126331',
    danger: night ? '#FFA19B' : '#B32323',
    warning: night ? '#FFB670' : '#A84B08',
  }
  for (const [key, value] of Object.entries(colors)) css.setProperty('--' + key, value)
  const cjk = [
    '"Alibaba PuHuiTi 3.0"',
    '"阿里巴巴普惠体 3.0"',
    '"Alibaba PuHuiTi 3.0 55 Regular"',
    '"Alibaba PuHuiTi"',
    ...(s.language === 'zh-TW'
      ? ['Microsoft JhengHei UI', 'PingFang TC', 'Noto Sans CJK TC']
      : ['Microsoft YaHei UI', 'PingFang SC', 'Noto Sans CJK SC']),
  ]
  css.setProperty('--mono', [s.mono, 'Consolas', 'Menlo', 'Noto Sans Mono', ...cjk, 'monospace'].filter(Boolean).join(','))
  css.setProperty('--chat-width', s.width + 'px')
  css.setProperty('--chat-size', s.size + 'px')
  css.setProperty('--mono-weight', String(s.monoWeight))
  // Prefer a family covering both Latin and CJK so mixed labels share a baseline.
  const ui = [s.face, ...cjk, 'Segoe UI', 'system-ui', 'sans-serif'].filter(Boolean).join(',')
  css.setProperty('--ui-font', ui)
  css.fontFamily = ui
  css.fontWeight = String(s.faceWeight)
  const update = () => apply(s)
  dark.onchange = update
}
