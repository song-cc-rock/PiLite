import labels from './labels.json'

export const isMac = () => navigator.platform.startsWith('Mac')

export function shortcutLabel(label: string, mac = isMac()) {
  const text = t(label)
  return mac ? text.replace(/Ctrl\s*\+\s*/g, '⌘').replace(/Alt\s*\+\s*/g, '⌥')
    .replace(/Shift\s*\+\s*/g, '⇧').replace(/\bEnter\b/g, '↩') : text
}
export function t(label: string) {
  const pair = Object.hasOwn(labels, label) ? labels[label as keyof typeof labels] : undefined
  const text = pair && document.documentElement.lang === 'en'
    ? pair[1]
    : pair && document.documentElement.lang === 'zh-TW'
      ? pair[0]
      : label
  if (pair && (label.includes('回收站') || label.includes('资源管理器')) && isMac()) {
    return text.replace('回收站', '废纸篓').replace('資源回收筒', '垃圾桶').replace('Recycle Bin', 'Trash')
      .replace('资源管理器', '访达').replace('檔案總管', 'Finder').replace('File Explorer', 'Finder')
  }
  return text
}
