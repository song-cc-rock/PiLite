import type { Settings } from './types'

export const accents = [
  ['default', '默认', ''],
  ['blue', '蓝色', '#245BCE'],
  ['green', '绿色', '#219653'],
  ['yellow', '黄色', '#F4BE23'],
  ['pink', '粉色', '#EA609F'],
  ['orange', '橙色', '#ED791A'],
  ['purple', '紫色', '#8052D9'],
  ['black', '黑色', '#111111'],
  ['custom', '自定义', ''],
] as const

export const validColor = (value?: string): value is string => typeof value === 'string' && /^#[\da-f]{6}$/i.test(value)
export function accentOverride(s: Pick<Settings, 'accent' | 'customAccent'>) {
  if (s.accent === 'custom' && validColor(s.customAccent)) return s.customAccent
  return accents.find(([key]) => key === s.accent)?.[2] || undefined
}

const rgb = (hex: string) => [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16))
function luminance(color: number[]) {
  const [r, g, b] = color.map((v) => v <= 10 ? v / 3294.6 : ((v / 255 + 0.055) / 1.055) ** 2.4)
  return 0.2126 * r + 0.7152 * g + 0.0722 * b
}
function contrast(a: number, b: number) {
  return (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05)
}

// Keep the chosen fill verbatim. Text, focus rings and small icons need their
// own readable shade, especially for yellow on white or black on dark themes.
export function accentColors([surface, ink, , , base, paper]: string[], override?: string) {
  const fill = override || base
  const color = rgb(fill), light = luminance(color)
  const backgrounds = [surface, paper].map((hex) => luminance(rgb(hex)))
  const ratio = (l: number) => Math.min(...backgrounds.map((bg) => contrast(l, bg)))
  let accent = fill
  if (override) {
    const target = rgb(ink)
    const minimum = ink === '#FFFFFF' || ink === '#000000' ? 7 : 5.5
    let shade = color
    for (let i = 1; i <= 20 && ratio(luminance(shade)) < minimum; i++) {
      shade = color.map((v, j) => Math.round(v + (target[j] - v) * i / 20))
    }
    if (shade !== color) accent = '#' + shade.map((v) => v.toString(16).padStart(2, '0')).join('')
  }
  return {
    accent,
    'theme-accent': base,
    'accent-fill': fill,
    'on-accent': contrast(light, 1) > contrast(light, 0) ? 'white' : 'black',
    'accent-edge': ratio(light) < 3 ? accent : 'transparent',
  }
}
