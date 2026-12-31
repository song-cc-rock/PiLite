import paths from './icons.json'
export function Icon({ name, size = 14 }: { name: string; size?: number }) {
  const d = paths[name as keyof typeof paths] || paths.file
  return (
    <svg
      aria-hidden="true"
      width={size}
      height={size}
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeLinecap="round"
      strokeLinejoin="round"
      strokeWidth={['arrowUp', 'arrowDown', 'context'].includes(name) ? 2.8 : 2}
    >
      <path d={d} />
    </svg>
  )
}
