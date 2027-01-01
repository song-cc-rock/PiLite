// The native runner loads dist/web with an in-memory store. Only the Tauri RPC
// boundary is mocked; the renderer, CSS, keyboard handling and cache API are real.
;(() => {
  const report = text => window.webkit.messageHandlers.qa.postMessage(text)
  window.addEventListener('error', e => report(`error: ${e.message}`))
  window.addEventListener('unhandledrejection', e => report(`rejection: ${e.reason}`))
  const model = { provider: 'openai', id: 'gpt-6.3-astra', name: 'GPT-6.3 Astra', reasoning: true }
  const defaultModel = `${model.provider}/${model.id}`
  let emit, started = false
  window.isTauri = true
  window.__TAURI_EVENT_PLUGIN_INTERNALS__ = { unregisterListener() {} }
  window.__TAURI_INTERNALS__ = {
    metadata: { currentWindow: { label: 'main' } }, transformCallback: f => f,
    async invoke(name, args) {
      if (name === 'initialize') return { providers: [{ id: model.provider, name: 'QA', models: [model.id] }], defaultModel }
      if (name === 'bundled_model_name') return args.model === defaultModel ? model.name : null
      if (name === 'agent_rpc' || name === 'runtime_task') started = true
      if (name.endsWith('|is_decorated')) return true
      if (name === 'update_status') return {}
      if (name === 'plugin:event|listen' && args.event.startsWith('pi:')) emit = payload => args.handler({ payload })
      if (name === 'agent_rpc') {
        if (args.settings.approval !== 'full') throw Error('Wrong new task approval')
        const { type, id } = args.command
        if (type === 'get_state') emit({ type: 'extension_ui_request', method: 'setStatus', statusKey: 'pilite-approval', statusText: 'ready' })
        const data = { get_state: { model, messageCount: 0 }, get_available_models: { models: [model] } }[type]
        emit({ type: 'response', success: true, command: type, id, data })
      }
    },
  }
  const find = s => document.querySelector(s)
  const sleep = ms => new Promise(resolve => setTimeout(resolve, ms))
  async function wait(selector) {
    for (let i = 0; i < 100; i++) {
      if (find(selector)) return find(selector)
      await sleep(30)
    }
    throw Error(`Missing ${selector}: ${document.body.innerText.slice(0, 240)}`)
  }
  async function anchored(button) {
    button.click()
    const popup = await wait('.ch-level')
    if (button.querySelector('.ch-truncate').textContent !== model.name || find('.ch-level-model').textContent !== model.name)
      throw Error('Model button and popup labels differ')
    const a = button.getBoundingClientRect(), b = popup.getBoundingClientRect()
    const gap = Math.min(Math.abs(b.top - a.bottom), Math.abs(a.top - b.bottom))
    if (Math.abs(gap - 5) > 1 || b.top < 0 || b.bottom > innerHeight || b.left < find('main').getBoundingClientRect().left)
      throw Error(`Popover gap ${gap}, button ${JSON.stringify(a)}, popup ${JSON.stringify(b)}`)
    button.click()
    await sleep(30)
  }
  window.addEventListener('DOMContentLoaded', async () => {
    report('step: load')
    await wait('.welcome .pill')
    await wait('.mac-leading')
    if (document.querySelectorAll('.mac-leading button').length !== 3 || find('.mac-toolbar .picker, .mac-project'))
      throw Error('Unexpected navigation controls')
    report('step: toolbar')
    const button = await wait('.ch-model')
    // The React effect registers RPC after the first paint.
    for (let i = 0; !emit && i < 50; i++) await sleep(30)
    if (!emit) throw Error('Chat subscription missing')
    if (started || button.querySelector('.ch-truncate').textContent !== model.name)
      throw Error('Welcome must show the display name without starting Pi')
    await anchored(button)
    const input = find('.ch-compose textarea')
    Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value').set.call(input, 'Long draft\n'.repeat(10))
    input.dispatchEvent(new Event('input', { bubbles: true }))
    report('step: draft')
    await wait('.ch-entry.ch-wrap')
    await anchored(button)
    report('step: settings')
    find('.side footer button').click()
    await wait('.st-panel')
    if (document.querySelectorAll('.st-tabs [role=tab]').length !== 8) throw Error('Missing settings tabs')
    const snapshot = JSON.stringify([{ id: 'offline', title: 'QA' }])
    localStorage.setItem('sessions', snapshot)
    window.cacheCleared = () => report(localStorage.getItem('sessions') === snapshot ? 'passed' : 'Lost session index')
    report('step: clear')
    report('clear')
  })
})()
