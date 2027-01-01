import { LinkBase } from './markdownLinks'
import { useEffect, useLayoutEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react'
import { Check, Pin, Search, Settings2, ShieldAlert, Star } from 'lucide-react'
import { EffortIcon, EffortMenu, effortName } from './chatEffort'
import { ask } from '@tauri-apps/plugin-dialog'
import { Icon } from './Icon'
import { compareModelNames, compareNames, ProviderIcon } from './ProviderIcon'
import { t } from './i18n'
import { ChatRuntime, modelId, type Props, type RequestUI } from './chatRuntime'
import { Composer } from './chatComposer'
import { PixelActivity } from './PixelActivity'
import { Answer, Copy, fmt, Metrics, selectedChatText, Transcript, UsagePanel } from './chatMessages'
import './chat.css'

const permissions = [
  ['ask', '请求批准', '每次调用工具前询问'],
  ['auto', '帮我批准', '自动批准项目内常规读取和常用 Git 查询，其余询问'],
  ['full', '完全访问', '所有工具免审批，包括执行命令和写入文件'],
]
function Models({ chat }: { chat: ChatRuntime }) {
  const { models, model } = chat.view,
    s = chat.props.settings
  const disabled: string[] = s.disabled || [],
    scoped = models.some((m) => disabled.includes(modelId(m)))
  const [tab, setTab] = useState(!scoped || disabled.includes(model) || models.every(m => disabled.includes(modelId(m))) ? '全部' : '已限定')
  const [favorites, setFavorites] = useState(() => new Set((localStorage.getItem('pilite.chat.favorites') || '').split('\n').filter(Boolean)))
  const pinned = localStorage.getItem('pilite.chat.defaultModel') || s.defaultModel
  function favorite(id: string) {
    const next = new Set(favorites)
    if (next.has(id)) next.delete(id)
    else next.add(id)
    localStorage.setItem('pilite.chat.favorites', [...next].join('\n'))
    setFavorites(next)
  }
  const [query, setQuery] = useState(''),
    [selected, setSelected] = useState(model)
  const rows = useRef<HTMLDivElement>(null)
  const vendor = (id: string) => s.providers?.find((p: { id: string }) => p.id === id)?.name || id
  const matches = models.filter(
    (m) =>
      (tab !== '已限定' || !disabled.includes(modelId(m))) &&
      (tab !== '收藏' || favorites.has(modelId(m))) &&
      `${m.name} ${modelId(m)} ${vendor(m.provider)}`.toLowerCase().includes(query.trim().toLowerCase()),
  )
  matches.sort((a, b) =>
    compareNames(vendor(a.provider), vendor(b.provider)) || compareNames(a.provider, b.provider) ||
    compareModelNames(a.name || a.id, b.name || b.id) || compareNames(modelId(a), modelId(b)),
  )
  const counts = new Map<string, number>()
  for (const m of matches) counts.set(m.provider, (counts.get(m.provider) || 0) + 1)
  const index = Math.max(
    0,
    matches.findIndex((m) => modelId(m) === selected),
  )
  useLayoutEffect(() => {
    rows.current?.children[index]?.scrollIntoView?.({ block: 'nearest' })
  }, [index, query, tab])
  return (
    <div
      className="ch-popup ch-models"
      onKeyDown={(e) => {
        if (e.nativeEvent.isComposing || !(e.target instanceof HTMLInputElement) || !matches.length) return
        if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
          e.preventDefault()
          setSelected(
            modelId(matches[(index + matches.length + (e.key === 'ArrowDown' ? 1 : -1)) % matches.length]),
          )
        }
        if (e.key === 'Enter') {
          e.preventDefault()
          chat.choose(matches[index])
        }
      }}
    >
      <label className="ch-model-search">
        <Search size={15} />
        <input autoFocus value={query} placeholder={t('筛选模型')} aria-label={t('筛选模型')}
          onChange={e => { setQuery(e.target.value); setSelected(model) }} />
      </label>
      <div className="ch-model-tabs">
        {(scoped ? ['已限定', '全部', '收藏'] : ['全部', '收藏']).map(label => (
          <button key={label} aria-pressed={tab === label} onClick={() => { setTab(label); setSelected(model) }}>
            {t(label)}
          </button>
        ))}
      </div>
      {!matches.length && (
        <p>{t(!models.length ? '登录订阅账号、填写 API Key，或连接自定义端点。' :
          tab === '收藏' && !favorites.size ? '点击模型旁的星标即可收藏。' : '未找到匹配的模型。')}</p>
      )}
      <div ref={rows} className="ch-model-list">
        {matches.map((m, i) => {
          const id = modelId(m)
          return (
            <div key={id}>
              {m.provider !== matches[i - 1]?.provider && <div className="ch-model-group">
                <ProviderIcon id={m.provider} size={14} />{vendor(m.provider)}<span>{counts.get(m.provider)}</span>
              </div>}
              <div className="ch-model-row" data-current={model === id} data-highlight={i === index} onMouseMove={() => setSelected(id)}>
                <button data-tip={id} aria-current={model === id} onClick={() => chat.choose(m)}>
                  <span className="ch-truncate">{m.name || m.id}</span>
                  {model === id && <Check size={15} />}
                </button>
                {!disabled.includes(id) && (
                  <button className="ch-pin" aria-label={t('设为默认')} data-tip={t(pinned === id ? '默认模型' : '设为默认')}
                    aria-pressed={pinned === id} onClick={() => chat.choose(m, true)}>
                    <Pin size={13} fill={pinned === id ? 'currentColor' : 'none'} />
                  </button>
                )}
                <button className="ch-star" aria-label={t(favorites.has(id) ? '取消收藏' : '收藏模型')}
                  data-tip={t(favorites.has(id) ? '取消收藏' : '收藏模型')} aria-pressed={favorites.has(id)} onClick={() => favorite(id)}>
                  <Star size={14} fill={favorites.has(id) ? 'currentColor' : 'none'} />
                </button>
              </div>
            </div>
          )
        })}
      </div>
      <footer><span>↑ ↓　↵</span><button onClick={() => { chat.menu(); chat.props.onSettings('models') }}>
        <Settings2 size={13} />{t('模型设置')}
      </button></footer>
    </div>
  )
}
function Tools({ chat }: { chat: ChatRuntime }) {
  const v = chat.view,
    disable = v.busy || v.connecting,
    full = v.approval === 'full'
  const activeModel = v.models.find(m => modelId(m) === v.model)
  const toggle = (key: string) => chat.menu(v.menu === key ? '' : key)
  const choose = async (mode: string) => {
    if (
      mode === 'full' &&
      !full &&
      !(await ask(
        t(
          '此对话中的工具将不再请求批准，命令可访问项目外文件和网络。重新打开此对话时仍然生效。仅在信任此任务时开启。',
        ),
        { title: t('完全访问'), kind: 'warning' },
      ))
    )
      return
    await chat.approval(mode)
  }
  return (
    <>
      <button
        data-ch-menu
        disabled={disable}
        className={full ? 'ch-warning' : ''}
        data-tip={t('工具权限')}
        onClick={() => toggle('permission')}
      >
        {full && <ShieldAlert size={14} />}
        {t(permissions.find((x) => x[0] === v.approval)?.[1] || '请求批准')}
      </button>
      <button
        data-ch-menu
        disabled={disable}
        className="ch-model"
        data-tip={v.model || t('切换模型')}
        onClick={() => toggle('model')}
      >
        <ProviderIcon id={v.model.split('/')[0]} size={14} />
        <span className="ch-truncate">
          {activeModel?.name ||
            v.model.slice(v.model.indexOf('/') + 1) ||
            `Pi  ·  ${t('选择模型')}`}
        </span>
        <Icon name="chevDown" size={10} />
      </button>
      {v.model && !v.model.startsWith('pilite') && (activeModel?.levels?.length ?? 2) > 1 && (
        <button data-ch-menu disabled={disable} data-tip={t('思考强度')} onClick={() => toggle('level')}>
          <EffortIcon level={v.effort} />
          {effortName(v.effort)}
        </button>
      )}
      {chat.props.settings.manualCompaction && !!v.messages.length && (
        <button disabled={disable} data-tip={t('压缩上下文')} onClick={() => void chat.compact().catch(chat.error)}>
          <Icon name="compress" size={11} />
          {t(v.compacting ? '压缩中' : '压缩')}
        </button>
      )}
      {v.menu === 'permission' && (
        <div className="ch-popup ch-permissions">
          {permissions.map(([mode, title, description]) => (
            <button key={mode} onClick={() => void choose(mode).catch(chat.error)}>
              <span>{v.approval === mode ? '✓' : ''}</span>
              <div className={mode === 'full' ? 'ch-warning' : ''}>
                {t(title)}
                <small>{t(description)}</small>
              </div>
            </button>
          ))}
        </div>
      )}
      {v.menu === 'level' && <EffortMenu key={v.model} chat={chat} levels={activeModel?.levels} />}
      {v.menu === 'model' && <Models chat={chat} />}
    </>
  )
}
function Prompt({ chat, request: r }: { chat: ChatRuntime; request: RequestUI }) {
  const dialog = useRef<HTMLDialogElement>(null)
  const [value, setValue] = useState(r.prefill || ''),
    [working, setWorking] = useState(false)
  useEffect(() => {
    const el = dialog.current!
    el.showModal()
    return () => el.close()
  }, [])
  async function answer(ok: boolean, choice?: string) {
    if (working) return
    setWorking(true)
    try {
      if (r.method === 'name') {
        if (ok) await chat.rename(value)
        else chat.menu()
      } else
        await chat.respond(
          r.id,
          r.method === 'confirm' ? { confirmed: ok } : ok ? { value: choice ?? value } : { cancelled: true },
        )
    } catch (e) {
      chat.error(e)
    } finally {
      setWorking(false)
    }
  }
  return (
    <dialog
      ref={dialog}
      className="ch-dialog"
      onCancel={(e) => {
        e.preventDefault()
        void answer(false)
      }}
      onKeyDown={(e) => e.stopPropagation()}
    >
      <form
        onSubmit={(e) => {
          e.preventDefault()
          void answer(true)
        }}
      >
        <b>{r.title || 'Pi'}</b>
        {r.message && <pre>{r.message}</pre>}
        {r.method === 'select' &&
          r.options?.map((option) => (
            <button key={option} type="button" disabled={working} onClick={() => void answer(true, option)}>
              {option}
            </button>
          ))}
        {r.method === 'editor' && (
          <textarea
            autoFocus
            rows={8}
            placeholder={r.placeholder}
            value={value}
            onChange={(e) => setValue(e.target.value)}
          />
        )}
        {['input', 'name'].includes(r.method) && (
          <input
            autoFocus
            placeholder={r.placeholder}
            value={value}
            onChange={(e) => setValue(e.target.value)}
          />
        )}
        <footer>
          <button type="button" disabled={working} onClick={() => void answer(false)}>
            {t('取消')}
          </button>
          {r.method !== 'select' && (
            <button disabled={working || (r.method === 'name' && !value.trim())} type="submit">
              {t(r.method === 'confirm' ? '允许' : '确定')}
            </button>
          )}
        </footer>
      </form>
    </dialog>
  )
}
function Progress({ chat }: { chat: ChatRuntime }) {
  const { tools, status, error, stopping, activity, busy } = chat.view
  const running = busy && !stopping && !error && tools.length > 0
  const { active } = chat.props
  const [, tick] = useState(0)
  useEffect(() => {
    if (active && running) {
      const timer = setInterval(() => tick((n) => n + 1), 1000)
      return () => clearInterval(timer)
    }
  }, [active, running])
  if (!running) {
    if (!status) return null
    if (activity && !error) {
      const history = activity === 'connecting' && !chat.props.welcome && !chat.view.messages.length
      return (
        <div role="status" className="ch-status ch-progress">
          <PixelActivity kind={activity} />
          <span className="ch-truncate">{history ? t('加载历史记录') : status}</span>
        </div>
      )
    }
    return (
      <div role="status" data-tip={status} className={'ch-status ch-truncate' + (error ? ' ch-error' : '')}>
        {status}
      </div>
    )
  }
  const tool = tools.find((x) => x.name === 'bash' || x.name === 'powershell') || tools[0]
  const elapsed = new Date(Date.now() - tool.start).toISOString().slice(11, 19)
  return (
    <>
      <div className="ch-jobs">
        {tools
          .filter((x) => x.name === 'Agent')
          .map((x) => (
            <div key={x.id}>
              <details>
                <summary>
                  {x.queued && <PixelActivity kind="queued" />}
                  {x.progress} {x.input}
                </summary>
                <pre>{x.trace}</pre>
              </details>
              <button onClick={() => void chat.respond('pilite-stop:' + x.id, {})}>{t('停止')}</button>
            </div>
          ))}
      </div>
      <div className="ch-status ch-progress" data-tip={tool.input}>
        <PixelActivity kind="tool" />
        <span className="ch-truncate">
          {fmt('正在执行 {0}', tool.name)} · {elapsed}
          {tools.length > 1 ? ' · ' + fmt('{0} 个工具并行', tools.length) : ''}{' '}
          {tool.name !== 'Agent' && tool.input.slice(0, 96)}
        </span>
      </div>
    </>
  )
}
function Queue({ chat }: { chat: ChatRuntime }) {
  const { queue, busy, connecting, stopping, error } = chat.view
  return queue.length ? (
    <div className="ch-queue">
      <header>
        <span className="ch-progress">
          {busy && !stopping && !error && <PixelActivity kind="queued" />}
          {fmt(busy ? '排队中 · {0}' : '已暂停 · {0}', queue.length)}
        </span>
        {!busy && (
          <button disabled={connecting} onClick={chat.resume}>
            {t('继续发送')}
          </button>
        )}
      </header>
      <div>
        {queue.map((d, i) => {
          const label = [d.text, ...d.files.map((a) => a.label)].filter(Boolean).join(' · ')
          return (
            <div key={i}>
              <span className="ch-truncate" data-tip={label}>
                {label}
              </span>
              <button aria-label={t('移除')} onClick={() => chat.remove(d)}>
                <Icon name="close" size={12} />
              </button>
            </div>
          )
        })}
      </div>
    </div>
  ) : null
}
export default function Chat(props: Props) {
  // Never reuse RPC state across IDs, even in an unkeyed parent. Promotion from
  // welcome to a saved session keeps the same controller during the first send.
  return <SessionChat key={props.session.id} {...props} />
}
function SessionChat(props: Props) {
  const linkBase = useMemo(
    () => ({ root: props.active ? props.session.root : '', document: '' }),
    [props.active, props.session.root],
  )
  const [chat] = useState(() => new ChatRuntime(props))
  chat.props = props
  const v = useSyncExternalStore(chat.listen, chat.snapshot),
    s = props.settings
  const scroll = useRef<HTMLDivElement>(null),
    lastTop = useRef(0),
    content = useRef<HTMLDivElement>(null),
    root = useRef<HTMLDivElement>(null)
  const [jump, setJump] = useState(false),
    [page, setPage] = useState<number>(),
    [quote, setQuote] = useState<string>()
  const [selection, setSelection] = useState<{ text: string; x: number; y: number }>()
  useLayoutEffect(chat.bindDraft, [chat, props.active, props.session.id, !!props.welcome])
  useEffect(chat.mount, [chat])
  useEffect(() => {
    if (!props.active) return
    function copy(e: ClipboardEvent) {
      if (e.defaultPrevented || !e.clipboardData || (e.target instanceof Element && e.target.closest('input, textarea, [contenteditable]'))) return
      const text = selectedChatText(content.current)
      if (text === undefined) return
      e.preventDefault()
      e.clipboardData.setData('text/plain', text)
    }
    document.addEventListener('copy', copy)
    return () => document.removeEventListener('copy', copy)
  }, [props.active])
  useEffect(() => {
    const signal = (connecting: boolean) =>
      window.dispatchEvent(
        new CustomEvent('pilite:connecting', { detail: { id: props.session.id, connecting } }),
      )
    signal(v.connecting)
    return () => {
      signal(false)
    }
  }, [props.session.id, v.connecting])
  useEffect(chat.syncConfig, [chat, props.active, s, v.busy, v.connecting])
  useEffect(() => {
    chat.refresh()
  }, [chat, s.showInput, s.showOutput, s.showCost, s.showCache, s.showContext])
  useEffect(() => {
    if (!v.menu && !selection) return
    const close = (e: PointerEvent) => {
      if (!(e.target as Element).closest('.ch-popup,[data-ch-menu]')) {
        chat.menu()
        setSelection(undefined)
      }
    }
    const key = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        chat.menu()
        setSelection(undefined)
      }
    }
    document.addEventListener('pointerdown', close)
    document.addEventListener('keydown', key)
    return () => {
      document.removeEventListener('pointerdown', close)
      document.removeEventListener('keydown', key)
    }
  }, [v.menu, selection, chat])
  function syncScroll(el: HTMLDivElement, pin: boolean) {
    if (pin) el.scrollTop = el.scrollHeight
    lastTop.current = el.scrollTop
    chat.follow = pin || el.scrollHeight - el.clientHeight - el.scrollTop < 32
    setJump(!chat.follow)
  }
  useLayoutEffect(() => {
    if (!props.active) return
    const el = scroll.current!
    function resize() {
      if (el.clientHeight) syncScroll(el, chat.follow)
    }
    const observer = new ResizeObserver(resize)
    observer.observe(el)
    observer.observe(content.current!)
    resize()
    return () => observer.disconnect()
  }, [props.active, chat])
  // Pin the outgoing bubble before paint, even if the content size didn't change.
  useLayoutEffect(() => {
    if (props.active && chat.follow) syncScroll(scroll.current!, true)
  }, [props.active, chat, chat.sendRevision])
  let start = page ?? Math.max(0, v.messages.length - 64)
  while (start > 0 && v.messages[start]?.role !== 'user') start--
  useLayoutEffect(() => {
    if (page == null && v.messages.length) setPage(start)
  }, [page, start, v.messages.length])
  const request =
    v.requests[0] ||
    (v.menu === 'name'
      ? { id: 'name', method: 'name', title: t('设置会话显示名称'), prefill: props.session.title }
      : undefined)
  return (
    <div className="pilite-chat" ref={root}>
      {v.stats && (
        <div className="ch-usage">
          <button
            aria-label={t('会话统计')}
            data-ch-menu
            onClick={() => chat.menu(v.menu === 'stats' ? '' : 'stats')}
          >
            <Metrics settings={s} usage={v.stats.tokens} stats={v.stats} />
          </button>
          {v.menu === 'stats' && (
            <div className="ch-popup">
              <UsagePanel stats={v.stats} />
            </div>
          )}
        </div>
      )}
      <div className="ch-history">
        <div
          className="ch-scroll"
          ref={scroll}
          onScroll={(e) => {
            const el = e.currentTarget
            if (!props.active || !el.clientHeight) return
            // A scroll event from our last pin can arrive after more output, before ResizeObserver.
            // An unchanged offset isn't a user scrolling away from the bottom.
            if (chat.follow && el.scrollTop === lastTop.current) return
            syncScroll(el, false)
            if (start > 0 && el.scrollTop < 16 && !v.busy) {
              const previous = el.scrollHeight
              setPage(Math.max(0, start - 64))
              requestAnimationFrame(() => {
                el.scrollTop += el.scrollHeight - previous
              })
            }
          }}
        >
          <div
            ref={content}
            className="ch-messages"
            onClickCapture={(e) => {
              if ((e.target as Element).closest('[aria-expanded=false]')) chat.follow = false
            }}
            onMouseUp={(e) => {
              if (!s.selectionMenu) return
              const text = selectedChatText(content.current)
              if (text?.trim())
                setSelection({
                  text,
                  x: Math.max(4, Math.min(e.clientX, innerWidth - 165)),
                  y: Math.max(4, e.clientY - 43),
                })
            }}
          >
            <LinkBase.Provider value={linkBase}>
              <Transcript messages={v.messages} start={start} settings={s} />
              {v.stream && <Answer streaming text={v.stream} />}
            </LinkBase.Provider>
          </div>
        </div>
        {jump && (
          <button
            className="ch-jump"
            aria-label={t('回到最新消息')}
            onClick={() => syncScroll(scroll.current!, true)}
          >
            <Icon name="arrowRight" size={16} />
          </button>
        )}
      </div>
      {!v.messages.length && props.welcome}
      <div className="ch-bottom">
        {v.notice && (
          <div className={'ch-notice' + (v.notice.error ? ' failed' : '')}>
            <span data-tip={v.notice.text} className="ch-truncate">
              {v.notice.text}
            </span>
            <button aria-label={t('关闭')} onClick={() => chat.update({ notice: undefined })}>
              <Icon name="close" size={12} />
            </button>
          </div>
        )}
        <Progress chat={chat} />
        <Queue chat={chat} />
        <Composer
          slot={chat.slot}
          active={props.active}
          root={props.session.root}
          settings={s}
          messages={v.messages}
          busy={v.busy}
          compacting={v.compacting}
          stopping={v.stopping}
          commands={v.commands}
          loadCommands={chat.loadCommands}
          error={chat.error}
          submit={chat.submit}
          interrupt={chat.interrupt}
          quote={quote}
          quoted={() => setQuote(undefined)}
        >
          <Tools chat={chat} />
        </Composer>
      </div>
      {selection && (
        <div
          className="ch-popup ch-selection"
          style={{ left: selection.x, top: selection.y }}
          onMouseDown={(e) => e.preventDefault()}
        >
          <Copy text={selection.text} />
          <button
            onClick={() => {
              setQuote(selection.text)
              setSelection(undefined)
            }}
          >
            {t('引用')}
          </button>
        </div>
      )}
      {request && props.active && <Prompt key={request.id} chat={chat} request={request} />}
    </div>
  )
}
