import labels from './labels.json'
export function t(label: string) {
  const pair = labels[label as keyof typeof labels]
  return pair && document.documentElement.lang === 'en'
    ? pair[1]
    : pair && document.documentElement.lang === 'zh-TW'
      ? pair[0]
      : label
}
