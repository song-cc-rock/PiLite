import labels from './labels.json'

export const isMac = () => navigator.platform.startsWith('Mac')

export function shortcutLabel(label: string, mac = isMac()) {
  const text = t(label)
  return mac ? text.replace(/Ctrl\s*\+\s*/g, '⌘').replace(/Alt\s*\+\s*/g, '⌥')
    .replace(/Shift\s*\+\s*/g, '⇧').replace(/\bEnter\b/g, '↩') : text
}
export function t(label: string) {
  const pair = Object.hasOwn(labels, label) ? labels[label as keyof typeof labels] : undefined
  return pair && document.documentElement.lang === 'en'
    ? pair[1]
    : pair && document.documentElement.lang === 'zh-TW'
      ? pair[0]
      : label
}
