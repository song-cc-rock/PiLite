export interface Session {
  id: string
  isSide?: boolean
  root: string
  title: string
  created: number
  updated: number
  pinned?: boolean
  unread?: boolean
  completedUnread?: boolean
  archived?: boolean
}
export interface Settings {
  theme: string
  accent?: string
  customAccent?: string
  language: string
  face: string
  mono: string
  size: number
  width: number
  tools: string[]
  webTools: string[]
  [key: string]: any
}
