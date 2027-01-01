import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { invoke } from '@tauri-apps/api/core'
import { listen } from '@tauri-apps/api/event'
import { Check, Info } from 'lucide-react'
import logo from '../assets/Pi.svg'
import { version } from '../package.json'
import { t } from './i18n'
import { Icon } from './Icon'
import './updates.css'

const stages = {
  available: '下载更新', checking: '正在检查…', downloading: '正在下载', paused: '下载已暂停',
  verifying: '正在校验…', ready: '更新已就绪', failed: '更新失败',
}
type Status = { version: string | null; phase: keyof typeof stages; progress: number | null; error: string | null }
type Props = { directory: string; quit: (restart: boolean) => void }

function failure(error: string) {
  if (error === 'mac-location') return t('请将 PiLite 放在可写的“应用程序”文件夹后重试，或从 Releases 手动更新。')
  if (error === 'mac-bundle') return t('无法准备或验证 Mac 应用，原版本未更改。请重新下载或从 Releases 手动更新。')
  if (error === 'install') return t('请从已登记的安装目录启动 PiLite 后再更新。')
  if (error === 'checksum') return t('安装包 SHA256 校验失败，已取消更新。')
  if (error === 'manifest' || error === 'HTTP 404') return t('未找到对应的安装包或校验文件。')
  if (error === 'Invalid stable version') return t('无法识别正式版本。')
  if (/^HTTP \d+$/.test(error)) return t('GitHub 请求失败（{0}）。请稍后重试，或从仓库的 Releases 页面手动下载。').replace('{0}', error.slice(5))
  return t('无法连接 GitHub，请检查网络或代理设置后重试。')
}

export function UpdateButton(props: Props) {
  const [status, set] = useState<Status>()
  const [prompt, show] = useState(false)
  const prompted = useRef('')
  useEffect(() => {
    let disposed = false, revision = 0
    function receive(next: Status) {
      if (disposed) return
      revision++
      set(next)
      if (next.phase === 'ready' && next.version && next.version !== prompted.current && document.hasFocus() && !document.hidden) {
        prompted.current = next.version
        show(true)
      }
    }
    function refresh() {
      const token = ++revision
      void invoke<Status>('update_status').then(next => { if (token === revision) receive(next) }).catch(console.warn)
    }
    const listening = listen<Status>('update-status', ({ payload }) => receive(payload))
    void listening.then(() => { if (!disposed) refresh() }).catch(console.warn)
    window.addEventListener('focus', refresh)
    return () => {
      disposed = true
      window.removeEventListener('focus', refresh)
      void listening.then(off => off()).catch(console.warn)
    }
  }, [])
  if (!status?.version) return null
  const { phase, progress, error } = status
  const paused = phase === 'paused', active = phase === 'downloading'
  const ring = phase === 'checking' || phase === 'verifying' || active || (paused && progress !== null)
  const amount = active || paused ? progress : null
  const hint = [`${t(stages[phase])} · v${status.version}`]
  if (active || paused) hint.push((amount == null ? '' : `${amount}% · `) + t(paused ? '点击继续，自动检查最新版本' : '点击暂停'))
  if (error) hint.push(failure(error))
  if (phase === 'failed') hint.push(t('重试'))
  const label = hint.join('\n')
  const path = active ? 'M8 6.5V13.5 M12 6.5V13.5' : paused ? 'M8 6.5L13 10L8 13.5Z' :
    phase === 'ready' ? 'M5.8 10L8.8 13L14.3 7' : phase === 'failed' ? 'M10 5.5V11 M10 14V14.2' : 'M10 5.5V14 M6.5 10.5L10 14L13.5 10.5'
  return <>
    <button className="update-button" aria-label={label} aria-live="polite" data-phase={phase}
      onClick={() => phase === 'ready' ? show(true) : void invoke('update_click').catch(console.warn)}>
      <svg width="20" height="20" viewBox="0 0 20 20" stroke="currentColor" fill="none" strokeWidth="1.6" aria-hidden="true">
        <circle cx="10" cy="10" r="9.2" opacity={ring ? 0.22 : 1} />
        {ring && <circle className={amount == null ? 'update-spin' : ''} cx="10" cy="10" r="9.2" stroke="var(--accent)" pathLength={100} strokeDasharray={`${amount ?? 25} 100`} transform="rotate(-90 10 10)" />}
        <path d={path} strokeLinecap="round" strokeLinejoin="round" strokeWidth="2.2" />
      </svg>
    </button>
    {prompt && phase === 'ready' && createPortal(<Ready {...props} latest={status.version} close={() => show(false)} />, document.body)}
  </>
}

function Ready({ directory, quit, latest, close }: Props & { latest: string; close: () => void }) {
  const ref = useRef<HTMLDialogElement>(null)
  const [menu, toggle] = useState(false)
  const [restart, choose] = useState(true)
  const action = (value: boolean) => t(value ? '更新并重启' : '更新并关闭')
  useEffect(() => {
    const dialog = ref.current!
    dialog.showModal()
    return () => dialog.close()
  }, [])
  return <dialog ref={ref} className="update-dialog" aria-labelledby="update-heading" aria-describedby="update-warning"
    onKeyDown={e => e.stopPropagation()} onClick={() => toggle(false)} onCancel={e => {
      e.preventDefault()
      if (menu) toggle(false)
      else close()
    }}>
    <header>
      <span className="update-logo" aria-hidden="true">
        <img src={logo} width={46} height={46} alt="" />
        <Check size={21} strokeWidth={3} />
      </span>
      <h2 id="update-heading">{t('更新已就绪')}</h2>
      <div className="update-version">PiLite v{version} <Icon name="arrowRight" size={14} /> <strong>v{latest}</strong></div>
    </header>
    <div className="update-details">
      <p id="update-warning"><Info size={16} aria-hidden="true" />{t('更新会停止正在运行的任务并关闭终端，请先保存工作区。')}</p>
      {directory && <div className="update-folder">
        <Icon name="folder" size={16} />{t('对话工作目录')}
        <span className="update-path"><code dir="ltr" data-tip={directory} title={directory}>{directory}</code></span>
      </div>}
    </div>
    <div className="update-actions">
      <button aria-describedby="update-later" onClick={close}>{t('稍后更新')}</button>
      <div className="update-split">
        <button onClick={() => { close(); quit(restart) }}>{action(restart)}</button>
        <button aria-label={t('更新方式')} aria-expanded={menu} onClick={e => { e.stopPropagation(); toggle(!menu) }}>
          <Icon name="chevDown" size={16} />
        </button>
        {menu && <div className="shell-menu" role="group" aria-label={t('更新方式')}>
          {[true, false].map(v => (
            <button key={String(v)} aria-pressed={v === restart} onClick={() => choose(v)}>
              <Check size={14} strokeWidth={2.5} />{action(v)}
            </button>
          ))}
        </div>}
      </div>
    </div>
    <p id="update-later">{t('选择稍后更新，PiLite 将在下次退出时自动安装，不会重启。')}</p>
  </dialog>
}
