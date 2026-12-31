// Freeze the three WPF resource tables from the designated baseline, not HEAD.
import { execFileSync } from 'node:child_process'
import { writeFileSync } from 'node:fs'
const read = (name) => execFileSync('git', ['show', `v0.2.34:src/${name}.cs`], { encoding: 'utf8' })
const labels = {},
  icons = {},
  palettes = {}
for (const [, k, tw, en] of read('Language').matchAll(
  /\[("(?:\\.|[^"\\])*")\] = \(("(?:\\.|[^"\\])*"), ("(?:\\.|[^"\\])*")\)/g,
))
  labels[JSON.parse(k)] = [JSON.parse(tw), JSON.parse(en)]
for (const [, name, d] of read('Icon').matchAll(/\{ "(\w+)", "([^"]+)" \}/g)) icons[name] = d
for (const [, name, colors] of read('Theme').matchAll(/new\("([^"]+)", ("#[^\n)]+)\)/g))
  palettes[name] = JSON.parse(`[${colors}]`)
for (const [name, obj] of Object.entries({ labels, icons, palettes })) {
  console.log(name, Object.keys(obj).length)
  writeFileSync(new URL(`../src/${name}.json`, import.meta.url), JSON.stringify(obj, null, 2) + '\n')
}
