import { useLayoutEffect, useRef, useState } from 'react'
import { Channel, invoke } from '@tauri-apps/api/core'
import { Terminal as XTerm, type ITheme } from '@xterm/xterm'
import { FitAddon } from '@xterm/addon-fit'
import { Icon } from './Icon'
import { t } from './i18n'
import '@xterm/xterm/css/xterm.css'
import './terminal.css'

type Props = { root: string; onClose: () => void; active: boolean }
type Status = '终端正在启动' | '终端运行中' | '终端已退出' | '无法启动终端'
const modes = ['monitor', 'sun', 'moon'] as const
const tips = ['切换到浅色终端', '切换到深色终端', '终端跟随应用主题'] as const
const light: ITheme = {
  background: '#fbfbfc',
  foreground: '#24292f',
  cursor: '#24292f',
  selectionBackground: '#bfd7fb',
  black: '#24292f',
  red: '#cf222e',
  green: '#116329',
  yellow: '#7d4e00',
  blue: '#0969da',
  magenta: '#8250df',
  cyan: '#1b7c83',
  white: '#6e7781',
  brightBlack: '#57606a',
  brightRed: '#a40e26',
  brightGreen: '#1a7f37',
  brightYellow: '#633c01',
  brightBlue: '#218bff',
  brightMagenta: '#a475f9',
  brightCyan: '#3192aa',
  brightWhite: '#8c959f',
}
const dark: ITheme = {
  background: '#111318',
  foreground: '#d7dce5',
  cursor: '#d7dce5',
  selectionBackground: '#365b8a',
  black: '#1d222b',
  red: '#f87171',
  green: '#4ade80',
  yellow: '#facc15',
  blue: '#60a5fa',
  magenta: '#c084fc',
  cyan: '#22d3ee',
  white: '#e5e7eb',
  brightBlack: '#6b7280',
  brightRed: '#fca5a5',
  brightGreen: '#86efac',
  brightYellow: '#fde047',
  brightBlue: '#93c5fd',
  brightMagenta: '#d8b4fe',
  brightCyan: '#67e8f9',
  brightWhite: '#ffffff',
}

export default function Terminal(props: Props) {
  return <Sessions key={props.root} {...props} />
}

function Sessions({ root, active, onClose }: Props) {
  const [tabs, setTabs] = useState([1])
  const [current, select] = useState(1)
  const next = useRef(2)
  function add() {
    const id = next.current++
    setTabs([...tabs, id])
    select(id)
  }
  function close(id: number) {
    const remaining = tabs.filter((tab) => tab !== id)
    if (!remaining.length) return onClose()
    if (current === id) select(remaining[Math.max(0, tabs.indexOf(id) - 1)]!)
    setTabs(remaining)
  }
  const name = root.split(/[\\/]/).filter(Boolean).pop() || root
  return (
    <div className="pt-terminal">
      {tabs.length > 1 && (
        <div className="pt-tabs">
          {tabs.map((id) => (
            <div key={id} className={current === id ? 'selected' : ''}>
              <button title={root} onClick={() => select(id)}>
                <Icon name="terminal" size={13} />
                <span>
                  {name}
                  {id > 1 && ` (${id})`}
                </span>
              </button>
              <button title={t('关闭')} aria-label={t('关闭')} onClick={() => close(id)}>
                <Icon name="close" size={13} />
              </button>
            </div>
          ))}
        </div>
      )}
      {tabs.map((id) => (
        <Pane
          key={id}
          root={root}
          selected={current === id}
          active={active && current === id}
          add={add}
          onClose={() => close(id)}
        />
      ))}
    </div>
  )
}

function Pane({ root, active, selected, add, onClose }: Props & { selected: boolean; add: () => void }) {
  const host = useRef<HTMLDivElement>(null)
  const probe = useRef<HTMLSpanElement>(null)
  const term = useRef<XTerm | null>(null)
  const fit = useRef<FitAddon | null>(null)
  const [mode, setMode] = useState(0)
  const [night, setNight] = useState(false)
  const [status, setStatus] = useState<Status>('终端正在启动')
  const [failure, setFailure] = useState('')
  const [revision, restart] = useState(0)

  useLayoutEffect(() => {
    const node = host.current!
    const x = new XTerm({ cursorStyle: 'bar', cursorBlink: true, scrollback: 10000, theme: light })
    const addon = new FitAddon()
    term.current = x
    fit.current = addon
    x.loadAddon(addon)
    x.open(node)
    // Leave browser copy/paste shortcuts alone, but keep Ctrl+C as SIGINT without a selection.
    x.attachCustomKeyEventHandler(
      (e) => !(e.ctrlKey && !e.altKey && (e.code === 'KeyV' || (e.code === 'KeyC' && x.hasSelection()))),
    )
    const resize = new ResizeObserver(() => {
      if (node.clientWidth && node.clientHeight) addon.fit()
    })
    resize.observe(node)
    let disposed = false
    let ended = false
    let timer = 0
    let session: Promise<string> | undefined
    const stop = (id: string) => invoke('terminal_stop', { id }).catch(console.error)
    function end(error?: unknown) {
      if (disposed || ended) return
      ended = true
      x.options.disableStdin = true
      setStatus(error == null ? '终端已退出' : '无法启动终端')
      setFailure(error == null ? '' : String(error))
      void session?.then(stop, () => {})
    }
    const output = new Channel<string | null>((chunk) => {
      if (disposed || ended) return
      if (chunk === null) return end()
      x.write(Uint8Array.from(atob(chunk), (char) => char.charCodeAt(0)))
    })
    // Serialize writes (including xterm's own replies) and size changes across IPC.
    let queue = Promise.resolve()
    function send(command: string, args: Record<string, unknown>) {
      if (!session || disposed || ended) return
      queue = queue
        .then(async () => {
          const id = await session
          if (!disposed && !ended) await invoke(command, { id, ...args })
        })
        .catch(end)
    }
    x.onData((data) => send('terminal_write', { data }))
    x.onResize(({ cols, rows }) => send('terminal_resize', { cols, rows }))
    setStatus('终端正在启动')
    setFailure('')
    // Measure after layout and avoid launching a process for StrictMode's probe mount.
    const frame = requestAnimationFrame(() => {
      if (node.clientWidth && node.clientHeight) addon.fit()
      const started = performance.now()
      session = invoke<string>('terminal_start', { root, cols: x.cols, rows: x.rows, output })
      void session.then(() => {
        if (disposed || ended) return
        timer = window.setTimeout(
          () => {
            if (!disposed && !ended) setStatus('终端运行中')
          },
          Math.max(0, 300 - (performance.now() - started)),
        )
      }, end)
    })
    return () => {
      disposed = true
      cancelAnimationFrame(frame)
      clearTimeout(timer)
      resize.disconnect()
      if (!ended) void session?.then(stop, () => {})
      term.current = null
      fit.current = null
      x.dispose()
    }
  }, [root, revision])

  useLayoutEffect(() => {
    const node = probe.current!
    const x = term.current!
    function style() {
      const css = getComputedStyle(node)
      const green = (color: string) => Number(color.match(/[\d.]+/g)?.[1])
      const isDark = mode === 2 || (mode === 0 && green(css.backgroundColor) < green(css.color))
      setNight(isDark)
      x.options.theme = isDark ? dark : light
      x.options.fontFamily = css.fontFamily
      x.options.fontSize = parseFloat(css.fontSize)
      if (host.current?.clientWidth) fit.current?.fit()
    }
    style()
    const observer = new MutationObserver(style)
    for (let el: HTMLElement | null = node.parentElement; el; el = el.parentElement) {
      observer.observe(el, { attributes: true, attributeFilter: ['class', 'style', 'data-theme'] })
    }
    const system = matchMedia('(prefers-color-scheme: dark)')
    system.addEventListener('change', style)
    document.fonts.addEventListener('loadingdone', style)
    return () => {
      observer.disconnect()
      system.removeEventListener('change', style)
      document.fonts.removeEventListener('loadingdone', style)
    }
  }, [mode, revision])

  useLayoutEffect(() => {
    if (active) {
      fit.current?.fit()
      term.current?.focus()
    } else term.current?.blur()
  }, [active, revision])

  const starting = status === '终端正在启动'
  const running = status === '终端运行中'
  const tip = t(tips[mode]!)
  return (
    <section hidden={!selected} className={`pt-pane${night ? ' night' : ''}`}>
      <span ref={probe} className="pt-probe" />
      <div className="pt-head">
        <span className="pt-path" title={root}>
          <bdi>{root}</bdi>
        </span>
        <span
          className="pt-status"
          title={t(status)}
          role="status"
          aria-label={t(status)}
          style={{ background: starting ? '#facc15' : running ? '#4ade80' : '#f87171' }}
        />
        <button
          title={tip}
          aria-label={tip}
          onClick={() => {
            setMode((mode + 1) % 3)
            term.current?.focus()
          }}
        >
          <Icon name={modes[mode]!} size={14} />
        </button>
        <button title={t('新建终端')} aria-label={t('新建终端')} onClick={add}>
          <Icon name="plus" size={14} />
        </button>
        <button
          title={t('重启终端')}
          aria-label={t('重启终端')}
          disabled={starting}
          onClick={() => restart(revision + 1)}
        >
          <Icon name="refresh" size={14} />
        </button>
        <button title={t('关闭')} aria-label={t('关闭')} onClick={onClose}>
          <Icon name="close" size={14} />
        </button>
      </div>
      {!starting && !running && (
        <div className="pt-notice">
          {t(status)}
          {failure && ` · ${failure}`}
        </div>
      )}
      <div className="pt-host" ref={host} />
    </section>
  )
}
