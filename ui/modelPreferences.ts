import type { Settings } from './types'

export const defaultModelKey = 'pilite.chat.defaultModel'
export const defaultEffortKey = (model: string) => 'pilite.chat.defaultEffort:' + model

// Preview only enabled preferences. The live catalog still validates the choice before use.
export function preferredModel(s: Settings): string {
  return [localStorage.getItem(defaultModelKey), s.defaultModel].find(id =>
    typeof id === 'string' && id && !s.disabled?.includes(id) &&
    (s.importPi || s.providers?.some((p: { id: string }) => id.startsWith(p.id + '/'))),
  ) || ''
}

// Display only. Never use a cached name to select a model or to construct RPC calls.
const nameKey = (model: string) => 'pilite.chat.modelName:' + model
export function cachedModelName(model: string) {
  return model && localStorage.getItem(nameKey(model))
}

export function rememberModelName(model: string, name: string) {
  if (!model || !name || cachedModelName(model) === name) return
  try {
    localStorage.setItem(nameKey(model), name)
  } catch {
    // A full WebView store must not block a chat or a model change.
  }
}
