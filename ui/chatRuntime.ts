import { rpc, subscribe, stop } from './rpc'
import { isMac, t } from './i18n'
import type { Session, Settings } from './types'
import { builtins, draftFor, prepare, type DraftSlot, type Command, type Draft } from './chatComposer'
import { branch, fmt, parseMessage, toolInput, userMessage, type Message, type Stats } from './chatMessages'

export interface Props {
  session: Session
  active: boolean
  settings: Settings
  onTitle: (title: string) => void
  onBusy: (busy: boolean) => void
  onComplete?: () => void
  onSettings: (tab?: string) => void
  onOpenFile: (path: string) => void
  welcome?: React.ReactNode
}
export interface Model {
  provider: string
  id: string
  name: string
  input?: string[]
  reasoning?: boolean
  thinkingLevelMap?: Record<string, unknown>
  levels?: string[]
}
export const effortLevels = ['off', 'minimal', 'low', 'medium', 'high', 'xhigh', 'max']
export function supportedLevels(m: Model) {
  if (m.reasoning === false) return ['off']
  if (m.reasoning === undefined && !m.thinkingLevelMap) return effortLevels
  return effortLevels.filter(level => {
    const mapped = m.thinkingLevelMap?.[level]
    return mapped !== null && (mapped !== undefined || (level !== 'xhigh' && level !== 'max'))
  })
}
export const modelId = (m?: Model) => (m ? m.provider + '/' + m.id : '')
const defaultModelKey = 'pilite.chat.defaultModel'
const defaultEffortKey = (model: string) => 'pilite.chat.defaultEffort:' + model
export interface RequestUI {
  id: string
  method: string
  title: string
  message?: string
  options?: string[]
  placeholder?: string
  prefill?: string
}
export type Activity =
  | 'connecting' | 'working' | 'thinking' | 'waiting' | 'steering'
  | 'queued' | 'compacting' | 'retrying' | 'stopping'
interface Tool {
  id: string
  name: string
  input: string
  start: number
  trace?: string
  progress?: string
  queued?: boolean
}
interface View {
  messages: Message[]
  stream: string
  models: Model[]
  model: string
  effort: string
  approval: string
  busy: boolean
  connecting: boolean
  compacting: boolean
  stopping: boolean
  status: string
  activity?: Activity
  error: boolean
  notice?: { text: string; error: boolean }
  stats?: Stats
  menu: string
  requests: RequestUI[]
  queue: Draft[]
  commands: Command[]
  tools: Tool[]
}
interface ResponseHandler {
  type: string
  resolve: (result: any) => void
  reject: (error: Error) => void
}
function reason(e: unknown) {
  return e instanceof Error ? e.message : String(e)
}
function compactResult(data: any) {
  return (
    t('上下文压缩完成') +
    (data?.tokensBefore != null && data?.estimatedTokensAfter != null
      ? ' · ' +
        t('{0:N0} → 约 {1:N0} tokens')
          .replace('{0:N0}', data.tokensBefore.toLocaleString())
          .replace('{1:N0}', data.estimatedTokensAfter.toLocaleString())
      : '')
  )
}
function compactError(message: string) {
  const s = message.replace(/^Compaction failed: /i, '')
  if (/^Compaction (cancelled|aborted)$/.test(s)) return t('压缩已取消')
  if (s === 'Already compacted') return t('上下文已压缩，没有新内容。')
  if (s === 'Nothing to compact (session too small)') return t('当前对话较短，暂时无需压缩。')
  return fmt('上下文压缩失败：{0}', s)
}

/** Per-mounted-session RPC controller. The Pi process, not a UI cache, owns the transcript. */
export class ChatRuntime {
  props: Props
  readonly slot: DraftSlot
  view: View
  follow = true
  sendRevision = 0
  private listeners = new Set<() => void>()
  private panel: Omit<View, 'stream'>
  private pending = new Map<string, ResponseHandler>()
  private expirations = new Map<string, number>()
  private approved = false
  private online = false
  private connecting?: Promise<void>
  private running = false
  private failed = false
  private auto = false
  private commandsLoaded = false
  private buffer = ''
  private timer?: number
  private generation = 0
  private stopVersion = 0
  private currentModel = ''
  private currentEffort = ''
  private loaded = false
  private config = ''
  private mounted = false
  private stopFailed = false
  private get key() {
    return `pilite.chat.${this.props.session.id}.`
  }
  constructor(props: Props) {
    this.props = props
    this.slot = draftFor(props.session, !!props.welcome, props.active)
    const approval =
      this.slot.approval || localStorage.getItem(this.key + 'approval') ||
      // macOS attributes a child shell's privacy requests to PiLite. Ask before
      // arbitrary commands on new tasks, without changing saved permissions.
      (props.welcome && !isMac() ? 'full' : props.settings.approval || 'auto')
    this.view = {
      messages: [],
      stream: '',
      models: [],
      model: localStorage.getItem(this.key + 'model') || '',
      effort: localStorage.getItem(this.key + 'effort') || '',
      approval: ['full', 'auto', 'ask'].includes(approval) ? approval : 'ask',
      busy: false,
      connecting: false,
      compacting: false,
      stopping: false,
      status: '',
      error: false,
      menu: '',
      requests: [],
      queue: this.slot.queue,
      commands: [],
      tools: [],
    }
    this.panel = this.view
  }
  // Preview a saved preference without treating it as a validated session choice.
  // initialize() still resolves the actual model and supported effort before use.
  previewSelection() {
    if (this.view.model || !this.props.welcome || this.online) return this.view
    const s = this.props.settings
    const model = [localStorage.getItem(defaultModelKey), s.defaultModel].find(id =>
      id && !s.disabled?.includes(id) && (s.importPi || s.providers?.some((p: { id: string }) => id.startsWith(p.id + '/'))),
    ) || ''
    return { model, effort: model && localStorage.getItem(defaultEffortKey(model)) || '' }
  }
  bindDraft = () => {
    this.slot.bind(this.props.session, !!this.props.welcome, this.props.active)
    this.slot.approval = this.view.approval
    if (this.slot.hasDraft || !this.props.welcome) localStorage.setItem(this.key + 'approval', this.view.approval)
  }
  // window pilite:pending {id,pending:boolean,count:number}. Includes background
  // confirm/select/input/editor requests; clear on response, stop, or teardown.
  private reportPending(count: number) {
    window.dispatchEvent(
      new CustomEvent('pilite:pending', { detail: { id: this.props.session.id, pending: count > 0, count } }),
    )
  }
  snapshot = () => this.view
  panelSnapshot = () => this.panel
  streamSnapshot = () => this.view.stream
  listen = (fn: () => void) => {
    this.listeners.add(fn)
    return () => { this.listeners.delete(fn) }
  }
  private publish() {
    for (const listener of this.listeners) listener()
  }
  update = (patch: Partial<View>) => {
    const { busy, requests, connecting } = this.view
    this.panel = this.view = { ...this.view, ...patch }
    if (patch.queue) this.slot.update({}, patch.queue)
    if (this.mounted && requests.length !== this.view.requests.length)
      this.reportPending(this.view.requests.length)
    // Hidden sessions still drive approvals, notifications and the queue. Don't
    // reconcile their transcript and tools for every intermediate result.
    if (this.props.active || patch.requests || busy !== this.view.busy || connecting !== this.view.connecting)
      this.publish()
    if (this.mounted && busy !== this.view.busy) this.props.onBusy(this.view.busy)
  }
  notify = (status: string, error = false) => this.update({ status, error, activity: undefined })
  private progress(activity: Activity, status: string) {
    // Late queue/tool events must not replace the stop indicator while abort is in flight.
    if (this.view.stopping && activity !== 'stopping') return
    this.update({ activity, status, error: false })
  }
  error = (e: unknown) => this.notify(reason(e), true)
  menu = (menu = '') => this.update({ menu })
  openSelector = async () => {
    if (!this.online) await this.ensure()
    if (!this.mounted || !this.props.active || this.view.busy) return
    const { model, models } = this.view
    const levels = models.find(m => modelId(m) === model)?.levels
    this.menu(model && !model.startsWith('pilite') && (levels?.length ?? 2) > 1 ? 'level' : 'model')
  }
  private options() {
    return { ...this.props.settings, approval: this.view.approval }
  }
  configKey() {
    const s = this.props.settings
    return JSON.stringify([
      s.tools,
      s.webTools,
      s.providers,
      s.importPi,
      s.systemProxy,
      s.proxyUrl,
      s.usePowerShell,
      s.subagents,
      s.cacheMiss,
      s.steerAll,
      s.followAll,
      s.autoCompaction,
      s.chatDirectory,
      s.sessionDirectory,
    ])
  }
  mount = () => {
    this.mounted = true
    const unsubscribe = subscribe(this.props.session.id, this.receive)
    // Don't create a Node process or workspace just to show an empty welcome
    // screen. Warm up once on real input; a simultaneous send shares ensure().
    let unwatch: (() => void) | undefined
    const warm = () => {
      const { text, files } = this.slot.value
      if (this.props.welcome && !text.trim() && !files.length && !this.slot.queue.length) return
      unwatch?.()
      if (!this.online && !this.connecting) void this.ensure().catch(this.error)
    }
    if (this.props.welcome) unwatch = this.slot.listen(warm)
    const id = window.setTimeout(warm, 0)
    return () => {
      if (this.view.requests.length) this.reportPending(0)
      this.mounted = false
      this.clearExpirations()
      unwatch?.()
      unsubscribe()
      clearTimeout(id)
      clearTimeout(this.timer)
      if (!this.props.welcome || this.config) void stop(this.props.session.id).catch(console.error)
      this.offline(t('已停止。'))
    }
  }
  private offline(message: string) {
    this.generation++
    this.stopVersion++
    this.online = false
    this.approved = false
    this.running = false
    this.failed = false
    this.commandsLoaded = false
    this.connecting = undefined
    for (const handler of this.pending.values()) handler.reject(new Error(message))
    this.pending.clear()
  }
  private request(type: string, args: Record<string, unknown> = {}): Promise<any> {
    if (!this.mounted) return Promise.reject(new Error(t('已停止。')))
    const id = crypto.randomUUID()
    return new Promise((resolve, reject) => {
      const timeout = window.setTimeout(
        () => {
          this.pending.delete(id)
          reject(new Error(`Pi RPC ${type}: ${t('请求超时')}`))
        },
        type === 'compact' ? 600000 : type === 'prompt' ? 300000 : 30000,
      )
      const fail = (e: unknown) => {
        clearTimeout(timeout)
        this.pending.delete(id)
        reject(e)
      }
      this.pending.set(id, {
        type,
        resolve: (data) => {
          clearTimeout(timeout)
          resolve(data)
        },
        reject: fail,
      })
      rpc(this.props.session, { type, id, ...args }, this.options()).catch(fail)
    })
  }
  private ensure(): Promise<void> {
    if (!this.mounted) return Promise.reject(new Error(t('已停止。')))
    if (this.connecting) return this.connecting
    if (this.stopFailed) return Promise.reject(new Error(t('Pi 工具审批未启用。')))
    if (this.online) return Promise.resolve()
    const gen = this.generation
    this.update({ connecting: true, activity: 'connecting', status: t('连接 Pi'), error: false })
    this.config = this.configKey()
    this.connecting = this.initialize().finally(() => {
      if (gen === this.generation) {
        this.connecting = undefined
        this.update({ connecting: false })
      }
    })
    return this.connecting
  }
  private async initialize() {
    const state = await this.request('get_state')
    if (!this.approved) throw Error(t('Pi 工具审批扩展未加载，已阻止运行。'))
    // Reattaching to an existing child may miss agent_start. Apply the snapshot
    // now, not after catalog loading where it could undo a newer agent_settled.
    if (state.isStreaming) {
      this.running = true
      this.update({ busy: true })
    }
    const s = this.props.settings
    if (!this.loaded) {
      if (!this.props.welcome || state.messageCount !== 0) {
        const messages = branch(await this.request('get_entries'))
        this.update({ messages })
      }
      this.loaded = true
    }
    const catalog: { models: Model[] } = await this.request('get_available_models')
    // RPC models can also include provider headers. Store only display fields.
    const models = catalog.models
      .filter(
        (m) =>
          s.importPi ||
          !Array.isArray(s.providers) ||
          s.providers.some((p: { id: string }) => p.id === m.provider),
      )
      .filter((m) => !['openai', 'openai-codex'].includes(m.provider) || !m.id.endsWith('-healthcare'))
      .map(m => ({ provider: m.provider, id: m.id, name: m.name, input: m.input, levels: supportedLevels(m) }))
    const available = models.filter((m) => !(s.disabled || []).includes(modelId(m)))
    this.currentModel = modelId(state.model)
    this.currentEffort = state.thinkingLevel || ''
    const saved = this.view.model || (this.view.messages.length || state.isStreaming ? this.currentModel : '')
    const preferred = localStorage.getItem(defaultModelKey)
    const model =
      saved ||
      modelId(
        available.find((m) => modelId(m) === preferred) ||
          available.find((m) => modelId(m) === s.defaultModel) ||
          available.find((m) => m.provider === s.defaultProvider) ||
          available.find((m) => modelId(m) === this.currentModel) ||
          available[0],
      )
    const effort = this.resolveEffort(models.find(m => modelId(m) === model), !saved && !this.view.effort)
    this.update({ models, model, effort })
    this.auto = state.autoCompactionEnabled
    if (typeof s.autoCompaction === 'boolean' && s.autoCompaction !== this.auto) {
      await this.request('set_auto_compaction', { enabled: s.autoCompaction })
      this.auto = s.autoCompaction
    }
    for (const [type, current, all] of [
      ['set_steering_mode', state.steeringMode, s.steerAll],
      ['set_follow_up_mode', state.followUpMode, s.followAll],
    ]) {
      const mode = all ? 'all' : 'one-at-a-time'
      if (current !== mode) await this.request(type, { mode })
    }
    if (!this.approved) throw Error(t('Pi 工具审批未启用。'))
    this.online = true
    if (!models.length) this.notify(t('暂无已启用的模型，请在设置中连接供应商或启用模型。'), true)
    else if (!models.some((m) => modelId(m) === model)) this.notify(t('原模型不可用，请重新选择模型。'), true)
    else if (this.view.activity === 'connecting') {
      if (this.view.busy) this.progress('working', t('处理中'))
      else this.notify('')
    }
    this.refresh()
  }
  reload = async () => {
    if (this.view.busy || this.view.connecting) return
    this.offline(t('已停止。'))
    this.clearExpirations()
    this.update({ commands: [], requests: [], connecting: true })
    this.stopFailed = true
    try {
      await stop(this.props.session.id)
      this.stopFailed = false
      await this.ensure()
    } finally {
      this.update({ connecting: false })
    }
  }
  syncConfig = () => {
    if (this.online && this.config !== this.configKey() && !this.view.busy && this.props.active)
      void this.reload().catch(this.error)
  }
  approval = async (mode: string) => {
    this.menu()
    if (this.view.busy || this.view.connecting || mode === this.view.approval) return
    this.slot.approval = mode
    localStorage.setItem(this.key + 'approval', mode)
    this.update({ approval: mode })
    try {
      await this.reload()
    } catch (e) {
      this.error(e)
    }
  }
  private resolveEffort(m: Model | undefined, useDefault: boolean) {
    if (!m) return ''
    const model = modelId(m)
    const levels = m.levels || supportedLevels(m)
    const preferred = useDefault ? localStorage.getItem(defaultEffortKey(model)) : this.view.effort
    if (preferred && levels.includes(preferred)) return preferred
    return model === this.currentModel && levels.includes(this.currentEffort) ? this.currentEffort : ''
  }
  private remember(model: string, effort: string, asDefault = true) {
    if (!model) return
    localStorage.setItem(this.key + 'model', model)
    localStorage.setItem(this.key + 'effort', effort)
    // Background activity and temporary selections from “All models” stay session-local.
    if (!asDefault || !this.props.active || this.props.settings.disabled?.includes(model)) return
    localStorage.setItem(defaultModelKey, model)
    if (effort) localStorage.setItem(defaultEffortKey(model), effort)
    else localStorage.removeItem(defaultEffortKey(model))
  }
  choose = (m: Model, pin = false) => {
    const model = modelId(m)
    const effort = this.resolveEffort(m, model !== this.view.model)
    this.remember(model, effort)
    if (pin) {
      window.dispatchEvent(
        new CustomEvent('pilite:chat-settings', {
          detail: { defaultModel: model, defaultProvider: m.provider },
        }),
      )
    }
    this.update({ model, effort, menu: '', status: '', activity: undefined, error: false })
  }
  resetEffort = () => {
    const levels = this.view.models.find(m => modelId(m) === this.view.model)?.levels || effortLevels
    const initial = localStorage.getItem(this.key + 'initial-effort:' + this.view.model)
    const fallback = this.view.model === this.currentModel ? this.currentEffort : ''
    this.effort(initial && levels.includes(initial) ? initial : fallback)
  }
  effort = (level: string) => {
    this.remember(this.view.model, level)
    this.update({ effort: level, menu: this.view.menu === 'level' ? 'level' : '' })
  }
  private async select(version: number) {
    if (!this.approved) throw Error(t('Pi 工具审批未启用。'))
    const m = this.view.models.find((m) => modelId(m) === this.view.model)
    if (!m) {
      this.menu('model')
      throw Error(t('请选择有效的 Pi 模型。'))
    }
    if (this.currentModel !== this.view.model) {
      await this.request('set_model', { provider: m.provider, modelId: m.id })
      if (version !== this.stopVersion) throw Error(t('已停止。'))
      // Pi may adjust the level when switching models. Read it before applying an override.
      this.currentModel = this.currentEffort = ''
      const { thinkingLevel } = await this.request('get_state')
      if (version !== this.stopVersion) throw Error(t('已停止。'))
      this.currentModel = modelId(m)
      this.currentEffort = thinkingLevel || ''
      if (!this.view.effort && m.levels?.includes(this.currentEffort)) this.update({ effort: this.currentEffort })
    }
    if (this.view.effort && this.view.effort !== this.currentEffort) {
      const baseline = this.key + 'initial-effort:' + this.view.model
      if (this.currentEffort && !localStorage.getItem(baseline)) localStorage.setItem(baseline, this.currentEffort)
      await this.request('set_thinking_level', { level: this.view.effort })
      if (version !== this.stopVersion) throw Error(t('已停止。'))
      this.currentEffort = this.view.effort
    }
  }
  loadCommands = async () => {
    if (this.commandsLoaded) return
    this.commandsLoaded = true
    try {
      await this.ensure()
      const data = await this.request('get_commands')
      this.update({ commands: data.commands })
    } catch (e) {
      this.commandsLoaded = false
      this.error(e)
    }
  }
  refresh = (show = false) => {
    const s = this.props.settings
    if (!this.online || !(show || s.showInput || s.showOutput || s.showCost || s.showCache || s.showContext))
      return
    void this.request('get_session_stats')
      .then((stats) => this.update({ stats, ...(show ? { menu: 'stats' } : {}) }))
      .catch((e) => {
        if (show) this.error(e)
      })
  }
  private append = (m: Message) => this.update({ messages: [...this.view.messages, m] })
  private hint = (text: string) => this.append({ role: 'hint', text })
  private flush = (discard = false) => {
    clearTimeout(this.timer)
    this.timer = undefined
    if (!discard && this.buffer) this.append({ role: 'assistant', text: this.buffer })
    this.buffer = ''
    this.update({ stream: '' })
  }
  private end = (success: boolean) => {
    this.flush()
    this.running = false
    this.clearExpirations()
    const next = success && this.view.queue.length > 0
    const completed = success && !next && this.mounted && this.view.busy && !this.view.compacting
    this.update({
      tools: [],
      requests: [],
      stopping: false,
      busy: next,
      compacting: false,
      ...(this.view.activity ? { activity: undefined, status: '' } : {}),
    })
    if (completed) this.props.onComplete?.()
    this.refresh()
    if (next) void this.dispatch()
  }
  private receive = (e: any) => {
    const s = this.props.settings
    switch (e.type) {
      case 'response': {
        const handler = this.pending.get(e.id)
        if (!handler) return
        this.pending.delete(e.id)
        // send() already marked the prompt busy. An acknowledgement can arrive after abort.
        if (e.success) handler.resolve(e.data)
        else handler.reject(new Error(e.error?.message || e.error || e.command))
        break
      }
      case 'process_exit':
      case 'process_error': {
        const message = e.message || t('Pi 进程已退出。')
        if (e.type === 'process_exit' && !this.online && !this.pending.size) return
        this.offline(message)
        this.end(false)
        this.update({ connecting: false })
        this.notify(message, true)
        break
      }
      case 'extension_ui_request':
        if (e.method === 'setStatus' && e.statusKey === 'pilite-approval')
          this.approved = e.statusText === 'ready'
        if (e.method === 'setStatus' && e.statusKey === 'pilite-cache-miss' && s.cacheMiss && e.statusText)
          this.hint(e.statusText)
        if (['input', 'editor', 'confirm', 'select'].includes(e.method)) {
          if (this.view.stopping) {
            void this.respond(e.id, { cancelled: true })
            break
          }
          this.update({ requests: [...this.view.requests, e] })
          // Pi resolves timed dialogs locally without sending a dismissal event.
          if (e.timeout > 0)
            this.expirations.set(
              e.id,
              window.setTimeout(() => this.dismiss(e.id), e.timeout),
            )
        }
        if (e.method === 'notify') this.notify(e.message, e.notifyType === 'error')
        break
      case 'agent_start':
        this.running = true
        this.failed = false
        this.update({ busy: true })
        this.progress('working', t('处理中'))
        break
      case 'turn_start':
        this.failed = false
        break
      case 'message_update': {
        const event = e.assistantMessageEvent
        if (event?.type === 'thinking_start' && this.view.busy) this.progress('thinking', t('思考中'))
        if (event?.type !== 'text_delta') break
        this.buffer += event.delta
        // 后台只更新快照，切换回前台时 React 会重新读取完整文本。
        if (!this.view.stopping && (!this.view.stream || this.view.activity)) {
          this.update({ stream: this.buffer, status: '', activity: undefined, error: false })
        } else
          this.timer ??= window.setTimeout(() => {
            this.timer = undefined
            if (this.view.stream === this.buffer) return
            // Keep panelSnapshot stable: only the live answer subscribes to text.
            this.view = { ...this.view, stream: this.buffer }
            if (this.props.active) this.publish()
          }, 60)
        break
      }
      case 'message_end': {
        const message = parseMessage(e.message)
        // User bubbles are inserted at submit time, including steering/queued submissions.
        if (!message || message.role === 'user') break
        if (message.role === 'assistant') {
          this.flush(!!message.text)
          if (message.error) {
            this.failed = true
            this.notify(message.error, true)
          }
          if (s.droppedReasoning && Array.isArray(e.message.diagnostics))
            for (const d of e.message.diagnostics) {
              const kind =
                d.type === 'anthropic_input_transformations'
                  ? 'thinking_dropped'
                  : d.type === 'openai_input_transformations'
                    ? 'reasoning'
                    : ''
              const n = kind && d.details?.transformations?.filter((i: any) => i.type === kind).length
              if (n) this.hint(`供应商未将 ${n} 段历史推理传入模型。`)
            }
        }
        this.append(message)
        break
      }
      case 'tool_execution_start':
        this.update({
          tools: [
            ...this.view.tools,
            { id: e.toolCallId, name: e.toolName, input: toolInput(e.args), start: Date.now() },
          ],
        })
        break
      case 'tool_execution_update': {
        const d = e.partialResult?.details
        if (e.toolName === 'Agent' && d)
          this.update({
            tools: this.view.tools.map((tool) =>
              tool.id !== e.toolCallId
                ? tool
                : {
                    ...tool,
                    trace: Array.isArray(d.trace) ? d.trace.join('\n') : undefined,
                    progress: `${t(d.status || '')} · ${d.tokens} tokens`,
                    queued: d.status === '排队中',
                  },
            ),
          })
        break
      }
      case 'tool_execution_end':
        this.update({ tools: this.view.tools.filter((tool) => tool.id !== e.toolCallId) })
        if (!this.view.tools.length && this.view.busy) this.progress('waiting', t('等待模型响应'))
        break
      case 'queue_update': {
        const n = (e.steering?.length || 0) + (e.followUp?.length || 0)
        if (n && this.view.busy) this.progress('queued', fmt('排队中 · {0}', n))
        else if (this.view.activity === 'queued') {
          if (this.view.busy && !this.view.stream) this.progress('working', t('处理中'))
          else this.notify('')
        }
        break
      }
      case 'compaction_start':
        this.progress('compacting', t('上下文压缩中'))
        break
      case 'compaction_end':
        if (e.reason !== 'manual' && !this.view.stopping)
          this.notify(
            e.result ? compactResult(e.result) : compactError(e.errorMessage || 'Compaction cancelled'),
          )
        if (s.compactionCost && e.result?.usage?.cost?.total > 0)
          this.hint(`本次压缩估算费用 $${e.result.usage.cost.total.toFixed(4)}`)
        break
      case 'entry_appended':
        if (s.cacheWarm && e.entry?.type === 'usage' && e.entry.kind === 'cache_warm')
          this.hint(t('已预热上下文缓存。'))
        break
      case 'thinking_level_changed':
        this.currentEffort = e.level || ''
        if (this.currentModel && this.currentModel === this.view.model) {
          this.remember(this.currentModel, this.currentEffort, false)
          this.update({ effort: this.currentEffort })
        }
        break
      case 'auto_retry_start':
        this.progress('retrying', `${t('正在重试')} ${e.attempt}/${e.maxAttempts}`)
        break
      case 'agent_settled':
        this.running = false
        // Keep the stop barrier until abort returns: a new prompt dispatched
        // between clear_queue and abort would itself be aborted.
        if (this.view.stopping || !this.view.busy) break
        if (!this.view.compacting) {
          const ok = !e.aborted && !this.failed
          if (!this.failed) this.notify(ok ? '' : t('已停止。'))
          this.end(ok)
        }
        break
    }
  }
  private clearExpirations() {
    for (const timer of this.expirations.values()) clearTimeout(timer)
    this.expirations.clear()
  }
  private dismiss(id: string) {
    clearTimeout(this.expirations.get(id))
    this.expirations.delete(id)
    this.update({ requests: this.view.requests.filter((r) => r.id !== id) })
  }
  respond = async (id: string, response: Record<string, unknown>) => {
    // A stale modal must not authorize a request after timeout, stop or teardown.
    if (
      response.confirmed &&
      (!this.mounted ||
        this.view.stopping ||
        !this.approved ||
        !this.view.requests.some((r) => r.id === id && r.method === 'confirm'))
    )
      return
    try {
      await rpc(this.props.session, { type: 'extension_ui_response', id, ...response }, this.options())
      this.dismiss(id)
    } catch (e) {
      this.error(e)
    }
  }
  interrupt = async () => {
    if (!this.view.busy || this.view.stopping) return
    this.stopVersion++
    // Release a locally held queue head now, not on a late selection response or timeout.
    // Pi may still apply that selection, so force the next send to reselect its model.
    for (const handler of this.pending.values()) {
      if (handler.type === 'set_model' || handler.type === 'set_thinking_level') {
        this.currentModel = this.currentEffort = ''
        handler.reject(new Error(t('已停止。')))
      }
    }
    const requests = this.view.requests
    this.clearExpirations()
    this.update({ stopping: true, tools: [], requests: [] })
    this.progress('stopping', t('停止中'))
    try {
      await this.request('clear_queue')
      // Tool approval uses confirm without an AbortSignal. Abort waits for the
      // tool, so explicitly deny outstanding dialogs instead of hiding them.
      const abort = this.request('abort')
      await Promise.all([abort, ...requests.map(({ id }) => this.respond(id, { cancelled: true }))])
      if (this.view.stopping) {
        this.notify(t('已停止。'))
        this.end(false)
      }
    } catch (e) {
      this.offline(reason(e))
      await stop(this.props.session.id).catch(this.error)
      this.end(false)
      this.error(e)
    }
  }
  compact = async (customInstructions?: string) => {
    if (!this.props.settings.manualCompaction)
      throw Error(t('请先在「设置 → 常规 → 对话」中开启手动压缩上下文。'))
    if (!this.view.messages.length) throw Error(t('请先在当前对话中发送消息。'))
    if (this.view.busy) return
    await this.ensure()
    if (this.view.busy) return
    const version = this.stopVersion
    try {
      this.update({ busy: true, compacting: true, notice: undefined })
      this.progress('compacting', t('上下文压缩中'))
      await this.select(version)
      if (version !== this.stopVersion || !this.approved) throw Error(t('已停止。'))
      const result = await this.request('compact', { customInstructions })
      this.update({ notice: { text: compactResult(result), error: false } })
    } catch (e) {
      this.update({ notice: { text: compactError(reason(e)), error: true } })
    } finally {
      if (version === this.stopVersion) {
        this.notify('')
        this.end(false)
      }
    }
  }
  private async command(command: string, arg: string) {
    if (this.view.busy && !['session', 'copy'].includes(command))
      throw Error(t('请等待当前任务结束，或先停止任务。'))
    if (command === 'side' && this.props.session.isSide) throw Error(t('侧聊中不能再创建侧聊。'))
    if (['clone', 'side'].includes(command) && !this.view.messages.length)
      throw Error(t('请先在当前对话中发送消息。'))
    if (command === 'reload') {
      await this.reload()
      this.notify(t('已重新加载技能、提示词和工具。'))
      return true
    }
    if (command === 'compact') {
      await this.compact(arg || undefined)
      return true
    }
    await this.ensure()
    switch (command) {
      case 'copy': {
        const data = await this.request('get_last_assistant_text')
        if (!data?.text) throw Error(t('暂无可复制的回复。'))
        await navigator.clipboard.writeText(data.text)
        this.notify(t('已复制'))
        break
      }
      case 'auto-compact':
        await this.request('set_auto_compaction', { enabled: !this.auto })
        this.auto = !this.auto
        window.dispatchEvent(
          new CustomEvent('pilite:chat-settings', { detail: { autoCompaction: this.auto } }),
        )
        this.notify(t(this.auto ? '自动压缩已开启' : '自动压缩已关闭'))
        break
      case 'session':
        this.refresh(true)
        break
      case 'name':
        if (!arg) {
          this.menu('name')
          return true
        }
        await this.rename(arg)
        break
      case 'clone':
      case 'side':
        await this.clone(command === 'side', arg)
        break
    }
    return true
  }
  rename = async (name: string) => {
    const value = name.trim().replace(/[\r\n]+/g, ' ')
    if (!value) return
    await this.request('set_session_name', { name: value })
    this.props.onTitle(value)
    this.menu()
  }
  private async clone(side: boolean, arg: string) {
    if (!this.view.messages.length) throw Error(t('请先在当前对话中发送消息。'))
    const title = `${t(side ? '侧聊' : '副本')} · ${this.props.session.title}`
    window.dispatchEvent(
      new CustomEvent('pilite:clone', {
        detail: { source: this.props.session, title, side, draft: side ? arg : '' },
      }),
    )
  }
  submit = async (draft: Draft) => {
    const text = draft.text.trim(),
      parsed = /^\/(\S+)\s*([\s\S]*)$/.exec(text)
    if (parsed && builtins.some(([name]) => name === parsed[1])) {
      if (draft.files.length) throw Error(t('内置命令不支持附件。'))
      return this.command(parsed[1], parsed[2])
    }
    await this.send(draft)
    return true
  }
  remove = (draft: Draft) => this.update({ queue: this.view.queue.filter((d) => d !== draft) })
  resume = async () => {
    if (this.view.busy || this.view.connecting || !this.view.queue.length) return
    // get_state can reveal a still-running session. Leave its queue local until settlement.
    const version = this.stopVersion
    try {
      await this.ensure()
      if (version === this.stopVersion && !this.view.busy && this.view.queue.length) await this.dispatch()
    } catch (e) {
      this.error(e)
    }
  }
  private dispatch = async () => {
    const version = this.stopVersion
    const draft = this.view.queue[0]
    this.update({ busy: true, queue: this.view.queue.slice(1) })
    try {
      await this.send(draft, true)
    } catch (e) {
      const queue = [draft, ...this.view.queue]
      if (version !== this.stopVersion) return this.update({ queue })
      this.update({ queue, busy: false })
      this.error(e)
    }
  }
  private async send(draft: Draft, queued = false) {
    const { images, message } = prepare(draft)
    const version = this.stopVersion
    if (!this.online) await this.ensure()
    if (!this.mounted || version !== this.stopVersion) throw Error(t('已停止。'))
    if (!this.approved) throw Error(t('Pi 工具审批未启用。'))
    if (this.view.stopping || this.view.compacting) throw Error(t('请等待当前任务结束，或先停止任务。'))
    if (!queued && this.view.busy && this.props.settings.queueWhileBusy) {
      this.update({ queue: [...this.view.queue, draft] })
      return
    }
    const model = this.view.models.find((m) => modelId(m) === this.view.model)
    if (!this.view.models.length) {
      this.props.onSettings('models')
      throw Error(t('尚无可用模型。'))
    }
    if (images.length && model?.input && !model.input.includes('image'))
      throw Error(t('当前模型不支持图片，请切换模型。'))
    const steer = !queued && this.view.busy,
      first = !this.view.messages.length
    this.follow = true
    this.sendRevision++
    const bubble = userMessage(message, images)
    this.append(bubble)
    this.update({ busy: true, notice: undefined })
    if (steer) this.progress('steering', t('发送补充指令'))
    else this.progress('working', t('处理中'))
    try {
      if (!steer) await this.select(version)
      if (version !== this.stopVersion || !this.approved) throw Error(t('已停止。'))
      if (!steer && !queued) this.remember(this.view.model, this.view.effort)
      const result = await this.request('prompt', {
        message,
        images,
        streamingBehavior: steer ? 'steer' : 'followUp',
      })
      if (
        first &&
        ['', t('新任务'), t('新对话'), '新任务', '新对话', 'New chat', 'New task'].includes(
          this.props.session.title,
        )
      ) {
        const title = (bubble.original || bubble.text || t('图片')).replace(/[\r\n]+/g, ' ')
        this.props.onTitle(
          title.length > 48 ? title.slice(0, 48).replace(/[\uD800-\uDBFF]$/, '') + '…' : title,
        )
      }
      if (result?.disposition === 'handled' && !this.running && version === this.stopVersion) {
        this.notify('')
        this.end(true)
      }
    } catch (e) {
      this.update({ messages: this.view.messages.filter((m) => m !== bubble) })
      if (!steer && version === this.stopVersion) this.end(false)
      throw e
    }
  }
}
