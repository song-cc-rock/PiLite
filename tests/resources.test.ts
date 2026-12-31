import { expect, test } from 'vitest'
import { readdirSync, readFileSync } from 'node:fs'
import icons from '../src/icons.json'
import desktop from '../src/desktop-labels.json'
import labels from '../src/labels.json'
import palettes from '../src/palettes.json'

const sources = readdirSync('src')
  .filter((name) => /\.tsx?$/.test(name))
  .map((name) => readFileSync('src/' + name, 'utf8'))
  .join('\n')
test('static Chinese labels used by the desktop resolve in both secondary languages', () => {
  const all: Record<string, string[]> = { ...labels, ...desktop }
  const missing = new Set<string>()
  for (const [, text] of sources.matchAll(/\bt\('([^']+)'/g)) {
    if (!/[\u4e00-\u9fff]/.test(text)) continue
    const key = text.replaceAll('\\n', '\n')
    if (!all[key]?.[0] || !all[key]?.[1]) missing.add(key)
  }
  expect([...missing]).toEqual([])
})
test('baseline palettes and static icon names are available', () => {
  expect(Object.keys(palettes)).toHaveLength(13)
  for (const [, icon] of sources.matchAll(/<Icon\s+name="([^"]+)"/g))
    expect(Object.hasOwn(icons, icon), icon).toBe(true)
})
