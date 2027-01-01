import type { Settings } from './types'

// The shell needs defaults at boot, not the settings editors or their styles.
export const tools = ['read', 'grep', 'find', 'ls', 'edit', 'write', 'bash']
export const web = ['web_search', 'web_fetch']
export type Role = {
  id: string
  name: string
  description: string
  prompt: string
  model: string
  effort: string
  enabled: boolean
  tools: string[]
}
export type Config = { enabled: boolean; limit: number; roles: Role[] }
export type Agents = { global: Config; projects: Record<string, Config> }
export const roleDefaults = { model: '', effort: '', enabled: true, tools: tools.slice(0, 4) }
const defaultAgents: Agents = {
  projects: {},
  global: {
    enabled: false,
    limit: 3,
    roles: [
      {
        ...roleDefaults,
        id: 'explore',
        name: 'Explore',
        description: '只读检查代码库。',
        prompt: '查找与问题有关的代码，列出文件路径、关键符号和具体发现。不要修改文件。',
      },
      {
        ...roleDefaults,
        id: 'general-purpose',
        name: 'General Purpose',
        description: '执行独立的开发任务。',
        prompt: '按任务范围完成修改并运行必要检查，汇报结果与尚未验证的部分。',
        tools,
      },
      {
        ...roleDefaults,
        id: 'plan',
        name: 'Plan',
        description: '分析需求，制定实施计划。',
        prompt: '检查现有实现，梳理依赖、变更步骤和验收条件。不要修改文件。',
      },
    ],
  },
}

export const defaultSettings: Settings = {
  theme: '跟随系统',
  accent: 'default',
  customAccent: '#245BCE',
  language: 'zh-CN',
  face: '',
  faceWeight: 400,
  mono: '',
  monoWeight: 400,
  size: 14,
  width: 820,
  chatDirectory: '',
  sessionDirectory: null,
  retentionDays: 0,
  defaultProvider: '',
  defaultModel: null,
  importPi: false,
  providers: [],
  disabled: [],
  windows: {},
  systemProxy: true,
  proxyUrl: '',
  ctrlEnter: false,
  queueWhileBusy: false,
  autoCompaction: null,
  manualCompaction: false,
  expandSteps: false,
  expandThinking: false,
  selectionMenu: false,
  showInput: false,
  showOutput: false,
  showCache: false,
  showCost: false,
  showContext: false,
  steerAll: false,
  followAll: false,
  cacheMiss: false,
  cacheWarm: false,
  compactionCost: false,
  droppedReasoning: false,
  filesTab: false,
  filesHeight: null,
  tools: ['read', 'edit', 'write', 'bash'],
  webTools: [...web],
  subagents: defaultAgents,
  usePowerShell: false,
  notifications: false,
  notifyComplete: true,
  notifyInput: true,
  skills: { added: [], disabled: [] },
  plugins: [],
}
