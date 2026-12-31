import { invoke } from '@tauri-apps/api/core'
import { listen, type UnlistenFn } from '@tauri-apps/api/event'
import type { Session, Settings } from './types'

type Listener = (event: any) => void
interface Subscription {
  callbacks: Set<Listener>
  listening: Promise<UnlistenFn>
}
const subscriptions = new Map<string, Subscription>()
const stopping = new Map<string, Promise<void>>()

export function subscribe(id: string, cb: Listener): () => void {
  let sub = subscriptions.get(id)
  if (!sub) {
    const callbacks = new Set<Listener>()
    // 同一会话快速重开时，等旧进程发完退出事件再注册新监听。
    const register = () => listen(`pi:${id}`, ({ payload }) => {
      for (const listener of callbacks) listener(payload)
    })
    const pending = stopping.get(id)
    const listening = pending ? pending.then(register) : register()
    sub = { callbacks, listening }
    subscriptions.set(id, sub)
    void listening.catch((error) => {
      if (subscriptions.get(id) === sub) subscriptions.delete(id)
      for (const listener of callbacks) listener({ type: 'process_error', message: String(error) })
    })
  }
  const listener: Listener = (event) => cb(event)
  sub.callbacks.add(listener)
  return () => {
    if (!sub.callbacks.delete(listener) || sub.callbacks.size) return
    if (subscriptions.get(id) === sub) subscriptions.delete(id)
    void sub.listening.then((unlisten) => unlisten()).catch(console.error)
  }
}

// Register the event listener before the first write, including after React remounts.
export async function rpc(
  session: Session,
  command: Record<string, unknown>,
  settings: Settings,
): Promise<void> {
  const sub = subscriptions.get(session.id)
  await sub?.listening
  // An unmount (or React remount) while listen was pending must not spawn
  // a new child after cleanup, or send a stale approval to another controller.
  if (!sub || subscriptions.get(session.id) !== sub) throw Error('Pi session disconnected')
  await invoke<void>('agent_rpc', { id: session.id, root: session.root, command, settings })
}

export function stop(id: string): Promise<void> {
  const pending = stopping.get(id)
  if (pending) return pending
  const done = invoke<void>('agent_stop', { id }).finally(() => {
    stopping.delete(id)
  })
  stopping.set(id, done)
  return done
}

// Optional input is an API key for usage or catalog refresh, never an argv item.
export function runtimeTask(name: string, args: string[], input?: string): Promise<string> {
  return invoke<string>('runtime_task', { name, args, input })
}
