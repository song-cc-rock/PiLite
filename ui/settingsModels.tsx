import { useEffect, useImperativeHandle, useRef, useState, type Ref } from 'react'
import { ask } from '@tauri-apps/plugin-dialog'
import { Icon } from './Icon'
import { compareModelNames, compareNames, ProviderIcon } from './ProviderIcon'
import { t } from './i18n'
import { defaultModelKey, preferredModel, rememberModelName } from './modelPreferences'
import { invoke } from '@tauri-apps/api/core'
import { emit, listen } from '@tauri-apps/api/event'
import { openUrl } from '@tauri-apps/plugin-opener'
import type { Settings } from './types'
import { Toggle, type Editor } from './settingsGeneral'

const subscriptions: Record<string, string> = {
  openai: 'ChatGPT (Codex)',
  anthropic: 'Claude Pro / Max',
  'github-copilot': 'GitHub Copilot',
  'kimi-coding': 'Kimi Code',
}
const keys: Record<string, string> = {
  deepseek: 'DeepSeek',
  'minimax-cn': 'MiniMax',
  'kimi-coding': 'Kimi For Coding',
  'xiaomi-token-plan-cn': 'Xiaomi Token Plan',
  'zai-coding-cn': 'GLM',
  'qwen-token-plan-individual-cn': 'Qwen',
  opencode: 'OpenCode',
  openrouter: 'OpenRouter',
  openai: 'OpenAI',
  anthropic: 'Anthropic',
}
const ids = [...new Set([...Object.keys(keys), ...Object.keys(subscriptions)])]
const protocols = ['openai-completions', 'openai-responses', 'anthropic-messages', 'google-generative-ai']
type Provider = {
  id: string
  name: string
  endpoint: string
  api: string
  models: string[]
  apiKey?: string
  headers?: Record<string, string>
}
type Model = { Id: string; Name: string; ContextWindow: number | null }
type Catalog = {
  Builtins: Model[]
  Available: Model[]
  Auth: Record<string, string>
  Reserved: string[]
  ImportFailed?: boolean
  Offline?: boolean
}
type Custom = {
  id: string
  name: string
  endpoint: string
  api: string
  models: string
  secret: string
  enabled: boolean
  headers: [string, string][]
  old?: Provider
}
export type ModelEditor = { applyTo: (settings: Settings) => void; modelIds: () => string[] }
const custom = (p: Provider) => protocols.includes(p.api)
const format = (key: string, ...args: (number | string)[]) =>
  t(key).replace(/\{(\d+)\}/g, (_, n) => String(args[n]))
const belongs = (m: Model, id: string) =>
  m.Id.startsWith(id + '/') && (!['openai', 'openai-codex'].includes(id) || !m.Id.endsWith('-healthcare'))
const validSize = (v: string) => /^\d+$/.test(v) && +v > 0 && +v <= 2147483647
export function edit(p?: Provider, enabled = true): Custom {
  return {
    id: p?.id ?? 'new-provider',
    name: p?.name ?? '',
    endpoint: p?.endpoint ?? '',
    api: p?.api ?? protocols[0],
    models: p?.models.join(', ') ?? '',
    secret: '',
    headers: Object.entries(p?.headers ?? {}),
    enabled,
    old: p,
  }
}
export function parseProvider(form: Custom, reserved: string[]): Provider {
  const { old, api, secret } = form,
    id = form.id.trim(),
    endpoint = form.endpoint.trim().replace(/\/+$/, '')
  if (
    !/^[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}$/.test(id) ||
    (old ? old.id !== id : reserved.some((x) => x.toLowerCase() === id.toLowerCase()))
  )
    throw Error(t('Provider ID 无效或已被占用。'))
  const models = [
    ...new Set(
      form.models
        .split(/[,，]/)
        .map((x) => x.trim())
        .filter(Boolean),
    ),
  ]
  const url = URL.canParse(endpoint) ? new URL(endpoint) : null
  if (
    !models.length ||
    models.some((model) => /\p{Cc}/u.test(model)) ||
    !protocols.includes(api) ||
    !/^https?:\/\/[^/]/i.test(endpoint) ||
    /[\s\p{Cc}]/u.test(endpoint) ||
    !url ||
    url.username ||
    url.password ||
    /[?#\\]/.test(endpoint) ||
    (url.protocol !== 'https:' &&
      !(url.protocol === 'http:' && /^(localhost|127\.\d+\.\d+\.\d+|\[::1\])$/.test(url.hostname)))
  )
    throw Error(t('请填写 HTTPS 服务地址和模型 ID。本机服务也可使用 HTTP。'))
  if (/\p{Cc}/u.test(secret)) throw Error(t('请检查密钥和模型目录。'))
  if (old?.headers && Object.keys(old.headers).length && old.endpoint !== endpoint && form.headers.length)
    throw Error(t('更换服务地址前，请先移除原请求头。'))
  const seen = new Set<string>()
  const headers = Object.fromEntries(
    form.headers.map(([key, v]) => {
      const name = key.trim()
      if (!/^[a-zA-Z0-9_-]+$/.test(name) || !v.trim() || /\p{Cc}/u.test(v) || seen.has(name.toLowerCase()))
        throw Error(t('请检查请求头名称、重复项和内容。'))
      seen.add(name.toLowerCase())
      return [name, v]
    }),
  )
  return {
    id,
    name: form.name.trim() || id,
    endpoint,
    models,
    api,
    headers,
    apiKey: secret || (old?.endpoint === endpoint ? old.apiKey : undefined),
  }
}
function CustomForm({
  form,
  set,
  submit,
  cancel,
}: {
  form: Custom
  set: (v: Custom) => void
  submit: () => void
  cancel: () => void
}) {
  const change = (patch: Partial<Custom>) => set({ ...form, ...patch })
  const field = (k: 'id' | 'name' | 'endpoint' | 'secret' | 'models', label: string) => (
    <label>
      {t(label)}
      <input
        type={k === 'secret' ? 'password' : 'text'}
        autoComplete="off"
        autoFocus={k === 'id'}
        placeholder={k === 'secret' ? 'sk-…' : ''}
        value={form[k]}
        readOnly={k === 'id' && !!form.old}
        onChange={(e) => change({ [k]: e.target.value })}
      />
    </label>
  )
  return (
    <div className="st-scroll st-form">
      <div className="st-between">
        <b>{t(form.old ? '编辑 Provider' : '添加 Provider')}</b>
        <Toggle
          label=""
          title={t('启用')}
          checked={form.enabled}
          change={() => change({ enabled: !form.enabled })}
        />
      </div>
      <div className="st-pair">
        {field('id', 'Provider ID')}
        {field('name', '显示名称')}
      </div>
      {field('endpoint', '服务地址（含版本路径，如 https://api.openai.com/v1）')}
      {field(
        'secret',
        form.old?.apiKey ? 'API 密钥（同一地址留空保留原密钥）' : 'API 密钥（本地服务可留空）',
      )}
      <label>
        API
        <select value={form.api} onChange={(e) => change({ api: e.target.value })}>
          {protocols.map((v) => (
            <option key={v}>{v}</option>
          ))}
        </select>
      </label>
      {field('models', '模型 ID，多个用逗号分隔')}
      <small>Headers</small>
      {form.headers.map(([name, value], i) => (
        <div className="st-row" key={i}>
          <input
            aria-label={t('名称')}
            style={{ width: 160 }}
            value={name}
            onChange={(e) =>
              change({ headers: form.headers.map((r, j) => (j === i ? [e.target.value, value] : r)) })
            }
          />
          <input
            className="st-fill"
            type="password"
            aria-label="Header"
            value={value}
            onChange={(e) =>
              change({ headers: form.headers.map((r, j) => (j === i ? [name, e.target.value] : r)) })
            }
          />
          <button
            aria-label={t('删除')}
            onClick={() => change({ headers: form.headers.filter((_, j) => j !== i) })}
          >
            <Icon name="close" size={14} />
          </button>
        </div>
      ))}
      <button className="st-quiet" onClick={() => change({ headers: [...form.headers, ['', '']] })}>
        {t('＋ 添加 Header')}
      </button>
      <div className="st-row st-right">
        <button className="st-quiet" onClick={cancel}>
          {t('取消')}
        </button>
        <button className="st-primary" onClick={submit}>
          {t('完成')}
        </button>
      </div>
    </div>
  )
}
function Picker({
  catalog,
  pick,
  close,
}: {
  catalog: Catalog
  pick: (p: Provider) => void
  close: () => void
}) {
  const [query, setQuery] = useState('')
  const dialog = useRef<HTMLDialogElement>(null)
  useEffect(() => {
    const el = dialog.current!
    el.showModal()
    return () => el.close()
  }, [])
  const groups = [
    ['自定义', 'custom', { '': 'OpenAI / Anthropic compatible' }],
    ['订阅服务', 'oauth', subscriptions],
    ['API KEY', 'api_key', keys],
  ] as const
  const cards = groups
    .map(([heading, api, choices]) => {
      const buttons = Object.entries(choices)
        .sort(([, a], [, b]) => compareNames(a, b))
        .map(([id, name]) => {
          const alias = name === 'GLM' ? '智谱 智譜 Zhipu' : name === 'Qwen' ? '千问 千問' : ''
          const info =
            api === 'oauth'
              ? 'OAuth'
              : api === 'custom'
                ? t('自定义端点格式')
                : format('{0} 个模型', catalog.Builtins.filter((m) => belongs(m, id)).length)
          if (
            ![id, name, alias, t(heading), info].join(' ').toLowerCase().includes(query.trim().toLowerCase())
          )
            return null
          return (
            <button key={id} onClick={() => pick({ id, name, api, endpoint: id, models: [] })}>
              {id ? <ProviderIcon id={id} size={22} /> : <Icon name="plus" size={22} />}
              <div className="st-fill">
                <b>{t(name)}</b>
                <small>{info}</small>
              </div>
            </button>
          )
        })
        .filter(Boolean)
      return buttons.length ? (
        <div key={heading}>
          <small>{t(heading)}</small>
          <div className="st-cards">{buttons}</div>
        </div>
      ) : null
    })
    .filter(Boolean)
  return (
    <dialog ref={dialog} className="st-picker" onCancel={close} onKeyDown={(e) => e.stopPropagation()}>
      <div className="st-toolbar">
        <Icon name="search" size={14} />
        <input
          autoFocus
          className="st-fill"
          placeholder={t('搜索 Provider…')}
          value={query}
          onChange={(e) => setQuery(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === 'Enter')
              dialog.current?.querySelector<HTMLButtonElement>('.st-cards button')?.click()
          }}
        />
        <button aria-label={t('关闭')} onClick={close}>
          <Icon name="close" size={14} />
        </button>
      </div>
      <div className="st-scroll">{cards.length ? cards : t('未找到匹配的供应商。')}</div>
    </dialog>
  )
}
type LoginStep = { type: string; event: string; url: string; code: string }
export function loginAddress(id: string, step: LoginStep) {
  const url = new URL(step.url)
  if (url.protocol !== 'https:' || url.username || url.password || url.port || url.hash) throw Error()
  const path = url.origin + url.pathname
  if (
    step.type === 'auth_url' &&
    ((id === 'openai' && path === 'https://auth.openai.com/api/accounts/authorize') ||
      (id === 'anthropic' && path === 'https://claude.ai/oauth/authorize'))
  )
    return url.href
  if (
    step.type === 'device_code' &&
    ((id === 'github-copilot' && path === 'https://github.com/login/device') ||
      (id === 'kimi-coding' && ['auth.kimi.com', 'www.kimi.com', 'kimi.com'].includes(url.hostname)))
  )
    return url.href
  throw Error()
}
function task(s: Settings, name: string, args: string[], input?: string) {
  return invoke<string>('runtime_task', {
    name,
    args,
    input,
    options: { systemProxy: s.systemProxy, proxyUrl: s.proxyUrl },
  })
}
export async function readCatalog(s: Settings, list: Provider[], refresh?: Provider): Promise<Catalog> {
  const args = JSON.stringify([ids, list.map((v) => [v.id, v.api]), s.importPi, refresh?.id])
  return JSON.parse(await task(s, 'catalog', [args], refresh?.api === 'api_key' ? refresh.apiKey : undefined))
}
export function providerModels(provider: Provider, catalog: Catalog): Model[] {
  if (custom(provider))
    return provider.models.map((id) => ({ Id: provider.id + '/' + id, Name: id, ContextWindow: 128000 }))
  return (provider.api === 'api_key' ? catalog.Builtins : catalog.Available).filter((m) =>
    belongs(m, provider.id),
  )
}
function Quota({ s, provider, disabled }: { s: Settings; provider: Provider; disabled: boolean }) {
  const [status, setStatus] = useState(t('尚未查询'))
  const [busy, setBusy] = useState(false)
  const [items, setItems] = useState<{ Label: string; Value: string }[]>([])
  useEffect(() => {
    setItems([])
    setStatus(t('尚未查询'))
  }, [provider])
  async function refresh() {
    setBusy(true)
    setItems([])
    setStatus(t('正在查询…'))
    try {
      const data = await task(s, 'usage', [provider.id, provider.api], provider.apiKey)
      setItems(JSON.parse(data))
      setStatus(new Date().toLocaleTimeString())
    } catch {
      setStatus(t('查询失败，请检查凭据和网络后重试。'))
    } finally {
      setBusy(false)
    }
  }
  return (
    <>
      <div className="st-row">
        <h3>{t('用量')}</h3>
        <button aria-label={t('查询账户用量')} onClick={refresh} disabled={busy || disabled}>
          <Icon name="refresh" size={13} />
        </button>
        <small>{status}</small>
      </div>
      <div className="st-row">
        {items.map(({ Label, Value }, i) => (
          <div key={i}>
            <small>{t(Label)}</small>
            <b>{Value}</b>
          </div>
        ))}
      </div>
    </>
  )
}
export function ModelsPage({ s, patch, notify, ref }: Editor & { ref: Ref<ModelEditor> }) {
  const providers: Provider[] = s.providers
  const [catalog, setCatalog] = useState<Catalog>({ Builtins: [], Available: [], Reserved: ids, Auth: {} })
  const [busy, setBusy] = useState(true)
  const [error, setError] = useState('')
  const [selected, setSelected] = useState<string>(s.defaultProvider)
  const [draft, setDraft] = useState<Provider>()
  const [form, setForm] = useState<Custom>()
  const [picker, setPicker] = useState(false)
  const [search, setSearch] = useState('')
  const [enabledOnly, setEnabledOnly] = useState(false)
  const [secret, setSecret] = useState('')
  const request = useRef(0)
  const p = draft || providers.find((v) => v.id === selected) || providers[0]
  const disabled = new Set<string>(s.disabled)
  const enabled = (m: Model) => !disabled.has(m.Id)
  const models = (provider: Provider) => providerModels(provider, catalog)
  const [step, setStep] = useState<LoginStep>()
  const [code, setCode] = useState('')
  const cancelLogin = useRef<(() => void) | null>(null)
  const reply = useRef('')
  const all = providers.flatMap(models),
    current = p && !draft ? models(p) : [],
    configured = !!current.length
  const query = search.trim().toLowerCase()
  const visible = current
    .filter((m) => (!enabledOnly || enabled(m)) && (m.Id + ' ' + m.Name).toLowerCase().includes(query))
    .sort((a, b) =>
      Number(enabled(b)) - Number(enabled(a)) ||
      compareModelNames(a.Name || a.Id, b.Name || b.Id) || compareNames(a.Id, b.Id),
    )
  const count = (items: Model[]) => `${items.filter(enabled).length}/${items.length}`
  const oauth = p?.api === 'oauth',
    key = p?.api === 'api_key' || (p?.api === 'pi' && !!keys[p.id])
  function select(id: string, next?: Provider) {
    setSelected(id)
    setDraft(next)
    setForm(undefined)
    setSearch('')
    setEnabledOnly(false)
    setSecret('')
    notify('')
  }
  async function load(refresh?: Provider) {
    const generation = ++request.current
    setBusy(true)
    setError('')
    const list = refresh ? [...providers.filter((v) => v.id !== refresh.id), refresh] : providers
    try {
      const data = await readCatalog(s, list, refresh)
      if (generation !== request.current) return
      setCatalog(data)
      const preferred = preferredModel(s)
      if (preferred) {
        const model = data.Available.find(m => m.Id === preferred) || data.Builtins.find(m => m.Id === preferred)
        if (model) rememberModelName(model.Id, model.Name)
      }
      if (s.importPi && !data.ImportFailed) {
        const imported = [...new Set(data.Available.map((m) => m.Id.split('/')[0]))]
          .filter((id) => !list.some((v) => v.id === id))
          .map((id) => {
            const auth = data.Auth[id] === 'oauth' && subscriptions[id]
            return { id, endpoint: id, name: auth || keys[id] || id, api: auth ? 'oauth' : 'pi', models: [] }
          })
        patch({ providers: [...imported, ...providers], importPi: false })
      }
      if (refresh?.api === 'oauth' && draft && data.Auth[refresh.id] === 'oauth') commit(refresh)
      if (data.Offline || data.ImportFailed)
        setError(t(data.Offline ? '同步失败，已使用本地目录' : '未能读取旧版 Pi 配置。'))
    } catch (err) {
      if (generation === request.current) setError(String(err))
    } finally {
      if (generation === request.current) setBusy(false)
    }
  }
  useEffect(() => {
    void load()
    return () => {
      request.current++
      cancelLogin.current?.()
    }
  }, [])
  async function login() {
    if (
      catalog.Auth[p.id] === 'api_key' &&
      !(await ask(t('登录将替换本机 Pi 保存的该服务商 API 密钥，是否继续？')))
    )
      return
    setBusy(true)
    setError('')
    setCode('')
    reply.current = ''
    let cancelled = false,
      opened = false,
      failed = false
    const cancel = () => {
      cancelled = true
      if (reply.current) void emit(reply.current, '')
    }
    cancelLogin.current = cancel
    const token = crypto.randomUUID()
    const onStep = (message: LoginStep) => {
      if (message.type === 'ready') {
        reply.current = message.event
        if (cancelled) cancel()
        return
      }
      if (cancelled) return
      try {
        if (message.type !== 'manual_code' || !opened) {
          const address = loginAddress(p.id, message)
          opened = true
          void openUrl(address).catch(() => {
            failed = true
            cancel()
          })
        }
        setStep(message)
      } catch {
        failed = true
        cancel()
      }
    }
    try {
      const stop = await listen<LoginStep>('pilite-step-' + token, (e) => onStep(e.payload))
      try {
        if (!cancelled) await task(s, 'login', [p.id, token])
      } finally {
        stop()
      }
    } catch {
      if (!cancelled) failed = true
    }
    cancelLogin.current = null
    setStep(undefined)
    setCode('')
    if (failed) setError(t('登录失败'))
    if (!cancelled && !failed && opened) await load(p)
    else setBusy(false)
  }
  function store(provider: Provider, active?: boolean): Partial<Settings> {
    const index = providers.findIndex((v) => v.id === provider.id)
    const next =
      index < 0 ? [...providers, provider] : providers.map((v) => (v.id === provider.id ? provider : v))
    const off = new Set(disabled)
    if (active !== undefined && (!active || !models(provider).some(enabled))) {
      for (const m of models(provider))
        if (active) off.delete(m.Id)
        else off.add(m.Id)
    }
    return {
      providers: next,
      disabled: [...off],
      defaultProvider: index < 0 || !s.defaultProvider ? provider.id : s.defaultProvider,
    }
  }
  function commit(provider: Provider, active?: boolean) {
    patch(store(provider, active))
    select(provider.id)
  }
  function pending() {
    if (form && !catalog.Builtins.length) throw Error(error || t('正在读取…'))
    if (form) return parseProvider(form, [...catalog.Reserved, ...ids, ...providers.map((v) => v.id)])
    if (key && (secret || draft)) {
      if (!secret.trim() || !catalog.Builtins.some((m) => belongs(m, p.id)))
        throw Error(t('请检查密钥和模型目录。'))
      return { ...p, api: 'api_key', apiKey: secret.trim() }
    }
  }
  function accept() {
    try {
      const provider = pending()
      if (provider) commit(provider, form?.enabled)
    } catch (err) {
      notify((err as Error).message)
    }
  }
  useImperativeHandle(ref, () => ({
    modelIds: () => all.filter(enabled).map((m) => m.Id),
    applyTo(next) {
      // Only explicit Save / Done accepts a credential or provider draft.
      const list: Provider[] = next.providers,
        active = list.flatMap(models).filter((m) => !next.disabled.includes(m.Id))
      if (list.some((v) => models(v).length) && !active.length) throw Error(t('至少需要启用一个模型。'))
      if (!active.some((m) => belongs(m, next.defaultProvider)))
        next.defaultProvider = active[0]?.Id.split('/')[0] || list[0]?.id || ''
      if (
        next.defaultModel &&
        (!next.defaultModel.startsWith(next.defaultProvider + '/') ||
          next.disabled.includes(next.defaultModel) ||
          (active.some((m) => belongs(m, next.defaultProvider)) &&
            !active.some((m) => m.Id === next.defaultModel)))
      )
        next.defaultModel = null
      for (const [id, v] of Object.entries(next.windows)) {
        if (!validSize(String(v))) throw Error(t('上下文窗口须为正整数或留空。'))
        next.windows[id] = Number(v)
      }
      // Chat also caches a pinned model; don't let it override a new default provider.
      const pinned = localStorage.getItem(defaultModelKey)
      if (
        pinned &&
        (!pinned.startsWith(next.defaultProvider + '/') ||
          next.disabled.includes(pinned) ||
          (active.some((m) => belongs(m, next.defaultProvider)) && !active.some((m) => m.Id === pinned)))
      )
        localStorage.removeItem(defaultModelKey)
    },
  }))
  async function pick(provider: Provider) {
    setPicker(false)
    if (!provider.id) {
      select(selected)
      setForm(edit())
      return
    }
    const existing = providers.find((v) => v.id === provider.id)
    if (existing?.api === provider.api || (existing?.api === 'pi' && provider.api === 'api_key'))
      return select(provider.id)
    if (existing && !(await ask(t('接入成功后将替换当前供应商的登录方式，是否继续？')))) return
    if (provider.api === 'oauth' && catalog.Auth[provider.id] === 'oauth') {
      commit(provider)
      void load(provider)
    } else select(provider.id, provider)
  }
  async function remove() {
    if (!(await ask(t('从 PiLite 移除此供应商？不会注销本机账号或删除历史会话。')))) return
    const rest = providers.filter((v) => v !== p)
    const keep = (id: string) => !id.startsWith(p.id + '/')
    const windows = Object.fromEntries(Object.entries(s.windows).filter(([id]) => keep(id)))
    patch({
      providers: rest,
      windows,
      disabled: [...disabled].filter(keep),
      defaultProvider: s.defaultProvider === p.id ? rest[0]?.id || '' : s.defaultProvider,
    })
    select('')
  }
  function toggle(items: Model[], on: boolean) {
    const off = new Set(disabled)
    for (const m of items)
      if (on) off.delete(m.Id)
      else off.add(m.Id)
    if (all.some((m) => !off.has(m.Id))) patch({ disabled: [...off] })
  }
  const add = (
    <>
      <Icon name="plus" size={16} />
      {t('添加 Provider')}
    </>
  )
  return (
    <div className="st-col">
      <div className="st-split">
        <div className="st-side">
          <div className="st-model-total">
            <div className="st-between">
              <strong>{t('模型')}</strong>
              <span className="st-muted">{t('已启用')} {count(all)}</span>
            </div>
            <progress max={all.length || 1} value={all.filter(enabled).length} aria-label={t('已启用')} />
          </div>
          <div className="st-choices">
            {[...providers].sort((a, b) => compareNames(a.name, b.name)).map((v) => (
              <button key={v.id} onClick={() => select(v.id)} disabled={busy} aria-pressed={v === p}>
                <ProviderIcon id={v.id} size={16} />
                <span className="st-fill">{custom(v) ? v.name : t(v.name)}</span>
                <small>{count(models(v))}</small>
              </button>
            ))}
          </div>
          <button
            className="st-enable-all"
            disabled={!all.some((m) => !enabled(m))}
            onClick={() => patch({ disabled: [] })}
          >
            {t('启用全部模型')}
          </button>
          <button className="st-add" onClick={() => setPicker(true)} disabled={busy}>
            {add}
          </button>
        </div>
        {form ? (
          <CustomForm form={form} set={setForm} submit={accept} cancel={() => select(selected)} />
        ) : !p ? (
          <div className="st-scroll st-center st-empty">
            <Icon name="chip" size={24} />
            <h2>{t(busy ? '正在读取…' : '添加第一个供应商')}</h2>
            <span>{error || t('登录订阅账号、填写 API Key，或连接自定义端点。')}</span>
            <button disabled={busy} onClick={() => setPicker(true)} className="st-primary">
              {add}
            </button>
          </div>
        ) : (
          <div className="st-scroll st-model" key={p.id}>
            <div className="st-row st-provider-head">
              <ProviderIcon id={p.id} size={22} />
              <div className="st-fill">
                <h2 data-tip={p.name}>{custom(p) ? p.name : t(p.name)}</h2>
                <small>{oauth ? t('订阅') : key ? 'API KEY' : custom(p) ? 'PROVIDER' : 'Pi'}</small>
              </div>
              <small style={{ color: configured ? 'var(--success)' : undefined }}>
                {t(
                  busy
                    ? '正在读取…'
                    : oauth
                      ? configured
                        ? '●  已连接'
                        : '未登录'
                      : configured
                        ? '●  已配置'
                        : '未配置',
                )}
              </small>
              {configured && current.some(enabled) && s.defaultProvider !== p.id && (
                <button className="st-quiet" onClick={() => patch({ defaultProvider: p.id })}>
                  {t('设为默认')}
                </button>
              )}
              {oauth &&
                (cancelLogin.current ? (
                  <button onClick={() => cancelLogin.current?.()}>{t('取消')}</button>
                ) : (
                  <button disabled={busy || !catalog.Builtins.length} className="st-primary" onClick={login}>
                    {t(configured ? '重新登录' : '登录')}
                  </button>
                ))}
              {custom(p) && (
                <button className="st-quiet" onClick={() => setForm(edit(p, current.some(enabled)))}>
                  {t('编辑')}
                </button>
              )}
              {!draft && (
                <button className="st-danger" disabled={busy} onClick={remove}>
                  {t('删除')}
                </button>
              )}
            </div>
            {error && <div className="st-error">{error}</div>}
            {cancelLogin.current && (
              <p>
                {t(
                  step?.type === 'device_code'
                    ? '请在浏览器中确认设备码'
                    : step?.type === 'manual_code'
                      ? '若未自动返回，请在下方粘贴回调地址或授权码。'
                      : '等待浏览器登录…',
                )}{' '}
                <b>{step?.code}</b>
              </p>
            )}
            {step?.type === 'manual_code' && (
              <div className="st-row">
                <input
                  type="password"
                  autoComplete="off"
                  className="st-fill"
                  aria-label={t('授权码')}
                  value={code}
                  onChange={(e) => setCode(e.target.value)}
                />
                <button
                  disabled={!code.trim()}
                  onClick={() => {
                    void emit(reply.current, code.trim())
                    setCode('')
                    setStep(undefined)
                  }}
                >
                  {t('确定')}
                </button>
              </div>
            )}
            {key && (
              <div>
                <p className="st-muted">
                  {format(
                    '输入 {0} 的 API Key，即可启用 {1} 个模型。',
                    p.name,
                    catalog.Builtins.filter((m) => belongs(m, p.id)).length,
                  )}
                </p>
                <div className="st-row">
                  <input
                    autoFocus={!!draft}
                    type="password"
                    className="st-fill st-mono"
                    aria-label={t('API 密钥')}
                    value={secret}
                    placeholder={configured ? t('输入新密钥以替换') : 'sk-…'}
                    onChange={(e) => setSecret(e.target.value)}
                  />
                  <button className="st-quiet" onClick={accept} disabled={!secret.trim() || busy}>
                    {t('保存')}
                  </button>
                </div>
              </div>
            )}
            {((p.api === 'api_key' &&
              ['deepseek', 'openrouter', 'minimax-cn', 'kimi-coding'].includes(p.id)) ||
              (oauth && p.id === 'kimi-coding')) && (
              <Quota key={p.api} s={s} provider={p} disabled={!configured || !!secret} />
            )}
            {!draft && (
              <>
                <div className="st-row st-model-actions">
                  <h3>{t('可用模型')}</h3>
                  <small className="st-fill">
                    {t('已启用')} {count(current)}
                  </small>
                  <button className="st-quiet" onClick={() => toggle(current, true)}>
                    {t('全部开启')}
                  </button>
                  <button
                    className="st-quiet"
                    disabled={
                      !current.some(enabled) || current.filter(enabled).length === all.filter(enabled).length
                    }
                    onClick={() => toggle(current, false)}
                  >
                    {t('全部关闭')}
                  </button>
                  <button
                    className="st-quiet"
                    disabled={busy}
                    onClick={() => load(custom(p) ? undefined : p)}
                  >
                    {t('刷新模型目录')}
                  </button>
                </div>
                <div className="st-row st-filter">
                  <Icon name="search" />
                  <input
                    className="st-fill"
                    aria-label={t('筛选模型')}
                    placeholder={format('筛选 {0} 个模型…', current.length)}
                    value={search}
                    onChange={(e) => setSearch(e.target.value)}
                  />
                  <Toggle label={t('只看已启用')} checked={enabledOnly} change={() => setEnabledOnly(!enabledOnly)} />
                </div>
                <div className="st-models" key={`${enabledOnly}:${search}`}>
                  <div className="st-model-columns">
                    <span>{t('模型')}</span>
                    <span>{t('启用')}</span>
                    <span data-tip={t('上下文窗口（tokens），留空使用默认值。')}>{t('上下文窗口')}</span>
                  </div>
                  {visible.length ? (
                    visible.map((m) => {
                      const id = m.Id.slice(p.id.length + 1),
                        v = s.windows[m.Id] ?? ''
                      return (
                        <div key={m.Id} className="st-row">
                          <div className="st-fill">
                            {m.Name || id}
                            {m.Name && m.Name !== id && <small className="st-mono">{id}</small>}
                          </div>
                          <Toggle
                            checked={enabled(m)}
                            label=""
                            title={t('启用') + ' ' + id}
                            change={() => toggle([m], !enabled(m))}
                          />
                          <input
                            className="st-mono"
                            aria-label={t('上下文窗口') + ' · ' + id}
                            aria-invalid={!!v && !validSize(v)}
                            value={v}
                            placeholder={String(m.ContextWindow || t('默认'))}
                            onChange={(e) => {
                              const windows = { ...s.windows }
                              if (e.target.value) windows[m.Id] = e.target.value
                              else delete windows[m.Id]
                              patch({ windows })
                            }}
                          />
                        </div>
                      )
                    })
                  ) : (
                    <p>{t(current.length ? '未找到匹配的模型。' : '尚无可用模型。')}</p>
                  )}
                </div>
                <small>{t('至少需要保留一个启用的模型。')} {t('上下文窗口（tokens），留空使用默认值。')} {t('已打开的会话，重选该模型后生效。')}</small>
              </>
            )}
          </div>
        )}
      </div>
      {picker && <Picker catalog={catalog} close={() => setPicker(false)} pick={pick} />}
    </div>
  )
}
