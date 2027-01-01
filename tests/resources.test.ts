import { expect, test } from 'vitest'
import { readdirSync, readFileSync } from 'node:fs'
import icons from '../ui/icons.json'
import labels from '../ui/labels.json'
import palettes from '../ui/palettes.json'
import { accentColors, accentOverride, accents } from '../ui/accent'

const sources = readdirSync('ui')
  .filter((name) => /\.tsx?$/.test(name))
  .map((name) => readFileSync('ui/' + name, 'utf8'))
  .join('\n')
test('static Chinese labels used by the desktop resolve in both secondary languages', () => {
  const all: Record<string, string[]> = labels
  const missing = new Set<string>()
  for (const [, text] of sources.matchAll(/\bt\('([^']+)'/g)) {
    if (!/[\u4e00-\u9fff]/.test(text)) continue
    const key = text.replaceAll('\\n', '\n')
    if (!all[key]?.[0] || !all[key]?.[1]) missing.add(key)
  }
  expect([...missing]).toEqual([])
})
test('accent overrides keep text and controls legible on every palette', () => {
  expect(accentOverride({ accent: 'custom', customAccent: 'url(invalid)' })).toBeUndefined()
  expect(accentOverride({ accent: 'missing' })).toBeUndefined()
  const luminance = (hex: string) => {
    const [r, g, b] = hex.slice(1).match(/../g)!.map((pair) => parseInt(pair, 16) / 255)
      .map((c) => c <= .04045 ? c / 12.92 : ((c + .055) / 1.055) ** 2.4)
    return .2126 * r + .7152 * g + .0722 * b
  }
  const contrast = (a: number, b: number) => (Math.max(a, b) + .05) / (Math.min(a, b) + .05)
  for (const [, label] of accents) expect(labels[label]).toHaveLength(2)
  for (const p of Object.values(palettes)) {
    expect(accentColors(p).accent).toBe(p[4])
    for (const fill of [...accents.map(([, , hex]) => hex).filter(Boolean), '#FFFFFF', '#000000', p[0]]) {
      const colors = accentColors(p, fill)
      expect(colors['accent-fill']).toBe(fill)
      expect(contrast(luminance(colors['accent-control']), luminance(colors['on-action']))).toBeGreaterThanOrEqual(4.5)
      expect(contrast(luminance(colors['accent-control']), luminance(colors['on-accent-icon']))).toBeGreaterThanOrEqual(3)
      if (fill === '#219653') expect(colors['on-accent-icon']).toBe('#FFFFFF')
      expect(contrast(luminance(fill), luminance(colors['on-accent']))).toBeGreaterThanOrEqual(4.5)
      for (const bg of [p[0], p[5]]) {
        expect(contrast(luminance(colors.accent), luminance(bg))).toBeGreaterThanOrEqual(4.5)
        expect(contrast(luminance(colors['accent-selected']), luminance(bg))).toBeGreaterThanOrEqual(4.5)
      }
    }
  }
})
test('baseline palettes and static icon names are available', () => {
  expect(Object.keys(palettes)).toHaveLength(13)
  for (const [, icon] of sources.matchAll(/<Icon\s+name="([^"]+)"/g))
    expect(Object.hasOwn(icons, icon), icon).toBe(true)
})
