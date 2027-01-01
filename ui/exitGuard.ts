import { t } from './i18n'

export type ExitState = { running: boolean; drafts: boolean; dirty: boolean }

// Re-read state after each native dialog: new drafts and approvals can arrive while it is open.
export function exitGuard(
  state: () => ExitState,
  ask: (question: string) => Promise<boolean>,
  quit: (restartUpdate?: boolean, uninstall?: string) => Promise<void>,
) {
  let checking = false
  return async (restartUpdate = false, uninstall?: string) => {
    if (checking) return
    checking = true
    try {
      const questions = [
        ['running', '仍有任务在运行，停止任务并退出？'],
        ['drafts', '仍有未发送的消息，放弃草稿并退出？'],
        ['dirty', '有文件尚未保存，放弃更改并退出？'],
      ] as const
      const accepted = new Set<keyof ExitState>()
      for (;;) {
        const current = state()
        const next = questions.find(([risk]) => current[risk] && !accepted.has(risk))
        if (!next) return uninstall ? await quit(false, uninstall) : await quit(restartUpdate)
        if (!(await ask(t(next[1])))) return
        accepted.add(next[0])
      }
    } finally {
      checking = false
    }
  }
}
