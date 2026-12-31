import { existsSync, readFileSync, realpathSync, statSync, writeFileSync } from 'node:fs'
import { basename, dirname, isAbsolute, join, relative, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

// Only use PiLite's per-user allowlist. Never treat a project checkout as consent.
export function activePlugins(file, cwd) {
  if (!file || !existsSync(file)) return []
  const list = JSON.parse(readFileSync(file, 'utf8').replace(/^\uFEFF/, ''))
  const byName = new Map()
  for (const p of list) if (!p.Project) byName.set(p.Name, p)
  for (const p of list) if (p.Project && cwd && p.Project.toLowerCase() === cwd.toLowerCase()) byName.set(p.Name, p)
  return [...byName.values()].filter(p => p.Enabled && isAbsolute(p.Root) && existsSync(p.Root))
}

// Inspect only already loaded extensions. Browsing the gallery must never run package code.
export function pluginTools(file, plugins, loaded, reserved) {
  const names = new Set()
  for (const p of plugins) {
    const report = { Tools: [], Commands: [], Errors: [] }
    for (const path of p.Extensions) {
      const matches = e => e.path && resolve(e.path).toLowerCase() === resolve(path).toLowerCase()
      const ext = loaded.extensions.find(matches)
      if (!ext) {
        report.Errors.push(String(loaded.errors.find(matches)?.error ?? `Not loaded: ${path}`).slice(0,500))
        continue
      }
      for (const name of ext.tools.keys()) {
        if (reserved.has(name) || names.has(name) || !/^[a-zA-Z0-9_][a-zA-Z0-9_-]*$/.test(name)) {
          ext.tools.delete(name)
          report.Errors.push(`Tool name unavailable: ${name}`)
        } else { names.add(name); report.Tools.push(name) }
      }
      report.Commands.push(...ext.commands.keys())
    }
    if (/^[0-9a-f]{32}$/.test(p.Id)) {
      try { writeFileSync(join(dirname(file),p.Id,'status.json'), JSON.stringify(report)) }
      catch { /* The package may have been removed while the session was opening. */ }
    }
  }
  return [...names]
}

const inside = (root, path) => {
  const rel = relative(realpathSync(root), realpathSync(path))
  return !isAbsolute(rel) && !/^\.\.(?:[\\/]|$)/.test(rel)
}

export async function install(source, slot) {
  const { DefaultPackageManager } = await import('./node_modules/@earendil-works/pi-coding-agent/dist/core/package-manager.js')
  const { SettingsManager } = await import('./node_modules/@earendil-works/pi-coding-agent/dist/core/settings-manager.js')
  const cli = fileURLToPath(new URL('./npm-cli/bin/npm-cli.js', import.meta.url))
  const settingsManager = SettingsManager.inMemory(existsSync(cli) ? { npmCommand: [process.execPath, cli] } : {})
  const manager = new DefaultPackageManager({ cwd: slot, agentDir: slot, settingsManager, commandOutput: 'capture' })
  const local = isAbsolute(source) && !/^[\\/]{2}/.test(source)
  if (!local && !/^npm:(?:@[a-z0-9][\w.-]*\/)?[a-z0-9][\w.-]*(?:@[\w][\w.+-]*)?$/.test(source) &&
      !/^git:https:\/\/[a-z0-9.-]+(?:\/[\w-][\w.-]*){2,}(?:@[\w][\w.-]*)?$/i.test(source))
    throw Error('Expected npm:name[@version], git:https://host/owner/repo[@ref], or an absolute local path')
  if (!local) {
    process.env.npm_config_ignore_scripts = 'true'
    process.env.npm_config_audit = 'false'
    process.env.npm_config_fund = 'false'
    await manager.install(source)
  }
  const root = local ? resolve(source) : manager.getInstalledPath(source, 'user')
  if (!root || !existsSync(root) || (!local && !inside(slot,root))) throw Error('Package directory not found')
  const folder = statSync(root).isDirectory()
  const manifest = join(root,'package.json')
  const meta = folder && existsSync(manifest) ? JSON.parse(readFileSync(manifest,'utf8').replace(/^\uFEFF/,'')) : {}
  const resources = await manager.resolveExtensionSources([root])
  const paths = key => resources[key].filter(r => r.enabled).map(({path}) => {
    if (!inside(root,path)) throw Error('Resource outside package: ' + path)
    return path
  })
  const extensions = paths('extensions').map(path => {
    if (!statSync(path).isDirectory()) return path
    return ['index.ts','index.js','index.mjs'].map(f => join(path,f)).find(f => existsSync(f) && inside(root,f))
  }).filter(Boolean)
  if (extensions.some(p => !/\.[cm]?[jt]s$/i.test(p))) throw Error('Expected a JavaScript or TypeScript extension')
  const skills = paths('skills'), prompts = paths('prompts'), themes = paths('themes')
  if (!extensions.length && !skills.length && !prompts.length && !themes.length) throw Error('No Pi resources found')
  const text = (v, n) => typeof v === 'string' ? v.replace(/[\x00-\x1f]/g,' ').trim().slice(0,n) : ''
  return { Name: text(meta.name,214) || basename(root), Version: text(meta.version,80), Description: text(meta.description,800),
    Author: text(meta.author?.name ?? meta.author,120), Root: root, Extensions: extensions, Skills: skills, Prompts: prompts, Themes: themes }
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try { process.stdout.write(JSON.stringify(await install(process.argv[2], process.cwd()))) }
  catch (err) { process.stderr.write(err.message); process.exitCode = 1 }
}
