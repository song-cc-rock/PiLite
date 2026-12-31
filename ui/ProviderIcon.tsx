import { useId } from 'react'
import { Icon } from './Icon'
// Restored from v0.2.34 ProviderIcon.cs. See assets/ProviderIcons-LICENSE.txt.
import paths from './providerPaths.json'

const aliases = new Map([
  ['openai-codex', 'openai'],
  ['minimax-cn', 'minimax'],
  ['xiaomi-token-plan', 'xiaomi'],
  ['xiaomi-token-plan-cn', 'xiaomi'],
  ['zai-coding-cn', 'zai'],
  ['qwen', 'alibaba'],
  ['qwen-token-plan-individual-cn', 'alibaba'],
])
const logos = new Map<string, string[][]>(Object.entries(paths))
export const compareNames = new Intl.Collator('en', { numeric: true, sensitivity: 'base' }).compare

// Keep families alphabetical, but show newer dotted versions first within each family.
export function compareModelNames(a: string, b: string) {
  const version = /^(\D*)(\d+(?:\.\d+)*)?/
  const [, familyA, va = ''] = a.match(version)!
  const [, familyB, vb = ''] = b.match(version)!
  return compareNames(familyA, familyB) || compareNames(vb, va) || compareNames(a, b)
}

export function ProviderIcon({ id, size }: { id: string; size: number }) {
  const gradient = useId()
  const logo = logos.get(aliases.get(id) ?? id)
  if (!logo) return <Icon name="chip" size={size} />
  const [, start, end] = logo[0]
  return (
    <svg width={size} height={size} viewBox="0 0 24 24" aria-hidden="true" style={{ flexShrink: 0 }}>
      {end && (
        <defs>
          <linearGradient id={gradient}>
            <stop stopColor={start} />
            <stop offset="1" stopColor={end} />
          </linearGradient>
        </defs>
      )}
      {logo.map(([d, color], i) => (
        <path key={i} d={d} fill={end ? `url(#${gradient})` : color || 'currentColor'} />
      ))}
    </svg>
  )
}
