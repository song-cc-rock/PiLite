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

function mix(from: number[], to: number[], amount: number) {
  return from.map((v, i) => Math.round(v + (to[i] - v) * amount))
}
function hex(color: number[]) {
  return '#' + color.map((v) => v.toString(16).padStart(2, '0')).join('')
}

// Keep swatches exact. Controls need separation from the surface even without outlines.
export function accentColors([surface, ink, , , base, paper]: string[], override?: string) {
  const fill = override || base
  const color = rgb(fill), light = luminance(color)
  const backgrounds = [surface, paper].map((hex) => luminance(rgb(hex)))
  const ratio = (l: number) => Math.min(...backgrounds.map((bg) => contrast(l, bg)))
  const target = rgb(ink)
  function shade(minimum: number) {
    if (ratio(light) >= minimum) return fill
    for (let i = 1; i < 40; i++) {
      const candidate = mix(color, target, i / 40)
      if (ratio(luminance(candidate)) >= minimum) return hex(candidate)
    }
    return ink
  }
  const accent = override ? shade(ink === '#FFFFFF' || ink === '#000000' ? 7 : 5.5) : fill
  const control = shade(luminance(target) > luminance(rgb(surface)) ? 2.5 : 1.4)
  const controlLight = luminance(rgb(control))
  const actionText = contrast(controlLight, 1) >= 4.5 ? '#FFFFFF' : hex(mix([0, 0, 0], rgb(control), .16))
  const darkText = contrast(light, 0) > contrast(light, 1)
  const foreground = darkText ? '#000000' : '#FFFFFF'
  const tinted = mix(rgb(foreground), color, darkText ? 0.2 : 0.05)
  const selected = shade(4.5)
  return {
    accent,
    'theme-accent': base,
    'accent-fill': fill,
    'on-accent': contrast(light, luminance(tinted)) >= 4.5 ? hex(tinted) : foreground,
    'accent-selected': selected,
    'accent-control': control,
    'on-accent-icon': contrast(luminance(rgb(control)), 1) >= 3 ? '#FFFFFF' : hex(mix([0, 0, 0], rgb(control), 0.26)),
    'on-action': contrast(controlLight, luminance(rgb(actionText))) >= 4.5 ? actionText : '#000000',
  }
}
