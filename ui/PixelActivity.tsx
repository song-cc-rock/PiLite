import type { CSSProperties } from 'react'
import type { Activity } from './chatRuntime'

type Shade = 'solid' | 'soft' | 'dim' | 'head' | 'food'
type Pixel = (x: number, y: number, shade?: Shade) => void

// One strip per animation, built once. Only the transform advances, not React
// state, and the first frame doubles as the reduced-motion icon.
function strip(columns: number, frames: number, ms: number, draw: (frame: number, pixel: Pixel) => void) {
  const paths: Record<Shade, string> = { solid: '', soft: '', dim: '', head: '', food: '' }
  // A gutter prevents neighboring frames bleeding through on fractional DPI.
  const stride = columns * 4 + 4
  for (let i = 0; i < frames; i++) {
    draw(i, (x, y, shade = 'solid') => {
      const cell = `M${stride * i + x * 4 + 1} ${y * 4 + 1}`
      const head = 'm-1 -1h5v5h-5z m2 1h1.5v1.5h-1.5z' // 5px square with one eye
      paths[shade] += cell + (shade === 'head' ? head : 'h3v3h-3z')
    })
  }
  const style = {
    '--travel': -frames * stride + 'px',
    animationTimingFunction: `steps(${frames})`,
    animationDuration: frames * ms + 'ms',
  } as CSSProperties
  return {
    width: stride - 2,
    track: (
      <g style={style} fill="currentColor">
        {paths.dim && <path d={paths.dim} opacity=".3" />}
        {paths.soft && <path d={paths.soft} opacity=".6" />}
        <path d={paths.solid} />
        {paths.head && <path d={paths.head} fillRule="evenodd" />}
        {paths.food && <path d={paths.food} fill="var(--danger)" />}
      </g>
    ),
  }
}

const trail = [
  [6, 1], [7, 1], [8, 1], [9, 1], [9, 2], [9, 3], [8, 3], [7, 3], [6, 3],
  [5, 3], [4, 3], [4, 2], [3, 2], [2, 2], [2, 3], [1, 3], [0, 3], [0, 2],
  [0, 1], [0, 0], [1, 0], [2, 0], [3, 0], [3, 1], [4, 1], [5, 1],
]
const snake = strip(10, trail.length, 115, (i, pixel) => {
  for (let j = 0; j < 7; j++) {
    const [x, y] = trail.at(i - j)!
    pixel(x, y, j === 0 ? 'head' : j < 3 ? 'solid' : j < 5 ? 'soft' : 'dim')
  }
  const [x, y] = trail[i >= 3 && i < 15 ? 15 : 3]
  pixel(x, y, 'food')
})
const compress = strip(10, 10, 130, (i, pixel) => {
  const inset = [0, 0, 1, 1, 2, 2, 2, 1, 1, 0][i]
  for (const y of [0, 1, 2, 3]) {
    const middle = y === 1 || y === 2
    const x = inset + Number(middle)
    pixel(x, y, 'soft')
    pixel(9 - x, y, 'soft')
    if (middle || !inset) {
      pixel(4, y)
      pixel(5, y)
    }
  }
})
const queue = strip(6, 8, 135, (i, pixel) => {
  for (let x = 0; x < 3; x++) {
    const step = Math.floor(i / 2) - (2 - x)
    pixel(x * 2 + Number(step > 0), step === 0 && i % 2 ? .5 : 1.5, x === 2 ? 'solid' : 'soft')
  }
})
const wave = strip(5, 8, 125, (i, pixel) => {
  for (let x = 0; x < 5; x++) {
    const h = [1, 2, 3, 4, 3, 2, 1, 1][(i + 8 - x) % 8]
    for (let y = 0; y < h; y++) pixel(x, 3 - y, y === 0 ? 'soft' : 'solid')
  }
})
const orbit = strip(4, 12, 100, (i, pixel) => {
  const ring = [[1, 0], [2, 0], [3, 0], [3, 1], [3, 2], [3, 3], [2, 3], [1, 3], [0, 3], [0, 2], [0, 1], [0, 0]]
  for (let j = 0; j < ring.length; j++) {
    const [x, y] = ring.at(i - j)!
    pixel(x, y, j < 3 ? 'solid' : j < 6 ? 'soft' : 'dim')
  }
})
const terminal = strip(6, 6, 140, (i, pixel) => {
  pixel(0, .5)
  pixel(1, 1.5)
  pixel(0, 2.5)
  for (let x = 0; x < 3; x++) pixel(x + 3, 2.5, x < i ? 'solid' : 'dim')
})
const stop = strip(4, 5, 160, (i, pixel) => {
  for (let y = 0; y < 4; y++) {
    for (let x = 0; x < 4; x++) {
      if (x > 0 && x < 3 && y > 0 && y < 3) pixel(x, y)
      else if (i < 3) pixel(x, y, i === 1 ? 'soft' : 'dim')
    }
  }
})
const icons = {
  connecting: orbit, working: wave, thinking: snake, waiting: wave, steering: queue,
  queued: queue, compacting: compress, retrying: orbit, stopping: stop, tool: terminal,
}
export function PixelActivity({ kind }: { kind: Activity | 'tool' }) {
  const { width, track } = icons[kind]
  return (
    <svg
      key={kind}
      className="ch-pixels"
      data-activity={kind}
      aria-hidden="true"
      width={width}
      height="18"
      shapeRendering="crispEdges"
    >
      {track}
    </svg>
  )
}
