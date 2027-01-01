const params = new URLSearchParams(location.search)
const english = (params.get('lang') || navigator.language).toLowerCase().startsWith('en')
const language = document.querySelector('.language')
const screenButton = document.querySelector('.screen')
const viewer = document.querySelector('dialog')
const fullImage = viewer.querySelector('img')
const tour = document.querySelectorAll('.tour button')
const caption = document.querySelector('.caption')

if (english) {
  document.documentElement.lang = 'en'
  document.title = 'PiLite · A desktop client for the pi coding agent'
  document.querySelector('meta[name=description]').content = 'A lightweight desktop client for pi on Windows and macOS. Chat, review Git changes and edit project files in one window.'
  document.querySelectorAll('[data-en]').forEach(el => { el.textContent = el.dataset.en })
  language.textContent = '中文'
  language.lang = language.hreflang = 'zh-CN'
  language.href = '?lang=zh'
  screenButton.querySelector('img').alt = 'PiLite workspace. Click to enlarge.'
  viewer.querySelector('button').setAttribute('aria-label', 'Close')
}

// 发布时会移除缺失的安装包，只有两种架构都可用时才显示下拉框。
for (const [key, system] of [['win', 'Windows'], ['macos', 'macOS']]) {
  const links = document.querySelectorAll(`a[data-download^="${key}-"]`)
  if (links.length < 2) continue

  const group = document.createElement('div')
  group.className = key === 'win' ? 'button split primary' : 'button split'
  const download = document.createElement('a')
  download.className = 'download'
  download.textContent = system
  const picker = document.createElement('label')
  const select = document.createElement('select')
  select.setAttribute('aria-label', english ? `${system} architecture` : `${system} 处理器架构`)
  links[0].before(group)
  links.forEach(link => {
    const arch = link.dataset.download.endsWith('arm64') ? 'ARM64' : 'x64'
    const chip = link.textContent.replace(system + ' ', '')
    select.add(new Option(key === 'macos' ? `${arch} (${chip})` : arch, arch))
    link.remove()
  })
  picker.append(select)
  group.append(download, picker)
  function updateDownload() {
    const link = links[select.selectedIndex]
    download.href = link.href
    download.dataset.download = link.dataset.download
    download.setAttribute('aria-label', `${english ? 'Download' : '下载'} ${system} ${select.selectedOptions[0].text}`)
    picker.dataset.arch = select.value
  }
  select.addEventListener('change', updateDownload)
  updateDownload()
}

const captions = english ? [
  'Projects, conversations and files in a single window. Select a view or click the screenshot to zoom.',
  'Find recent conversations grouped by project.',
  'Review tool calls and release details in the conversation.',
  'Browse project files and see the current Git branch.'
] : [
  '项目、对话和文件并排显示。切换视图查看细节，或点击截图放大。',
  '按项目查找最近的对话。',
  '在对话里查看工具调用和版本发布结果。',
  '浏览项目文件树，查看当前 Git 分支。'
]
caption.textContent = captions[0]
tour.forEach((button, index) => {
  button.addEventListener('click', () => {
    tour.forEach(item => item.setAttribute('aria-pressed', String(item === button)))
    screenButton.dataset.view = index
    caption.textContent = captions[index]
  })
})

screenButton.addEventListener('click', () => {
  fullImage.classList.remove('large')
  viewer.showModal()
  fullImage.parentNode.scrollTo(0, 0)
})
viewer.addEventListener('click', e => {
  if (e.target === viewer) viewer.close()
})
fullImage.addEventListener('click', event => {
  const box = fullImage.parentNode
  const x = event.offsetX / fullImage.width
  const y = event.offsetY / fullImage.height
  if (fullImage.classList.toggle('large')) {
    box.scrollTo(x * fullImage.width - box.clientWidth / 2, y * fullImage.height - box.clientHeight / 2)
  } else box.scrollTo(0, 0)
})

const art = document.querySelector('.art')
const logo = art.querySelector('img')
const pointer = art.querySelector('.pointer')
const motion = matchMedia('(prefers-reduced-motion: no-preference)')
const points = [[13, 27], [27, 42], [49, 60], [77, 48], [70, 17], [34, 19]]
let idleTimer

function aim(x, y) {
  pointer.style.transform = `translate(${x}%, ${y}%) rotate(${(45 - x) * .3}deg)`
  logo.style.transform = `perspective(650px) rotateX(${(38 - y) * .35}deg) rotateY(${(x - 50) * .48}deg)`
}

function tap(spin = false) {
  if (!motion.matches) return
  pointer.querySelector('g').animate({ scale: [1, .78, 1] }, 280)
  pointer.querySelector('path').animate({ scale: [.45, 1.7], opacity: [1, 0] }, 410)
  const rotate = spin ? ['y 0deg', 'y 230deg', 'y 368deg', 'y 360deg'] : ['0deg', '-6deg', '3deg', '0deg']
  logo.animate({ translate: ['0', '0 -6%', '0 1%', '0'], rotate },
    { duration: 720, easing: 'ease-in-out', composite: 'add' })
}

// 鼠标静止时，像素指针在标志旁游走，偶尔轻点一下。
function wander(step = 0) {
  if (!motion.matches) return
  art.classList.add('idle')
  aim(...points[step])
  idleTimer = setTimeout(() => {
    if (step === 1 || step === 4) tap()
    idleTimer = setTimeout(() => wander((step + 1) % points.length), 620)
  }, 1260)
}

window.addEventListener('pointermove', event => {
  if (!motion.matches || event.pointerType === 'touch') return
  clearTimeout(idleTimer)
  art.classList.remove('idle')
  aim(5 + 75 * event.clientX / innerWidth, 6 + 62 * event.clientY / innerHeight)
  idleTimer = setTimeout(() => wander(), 3000)
})
art.addEventListener('click', () => tap(true))
motion.addEventListener('change', () => {
  clearTimeout(idleTimer)
  if (motion.matches) return wander()
  logo.style.transform = pointer.style.transform = ''
  art.getAnimations({ subtree: true }).forEach(animation => animation.cancel())
})
wander()

// 仅更新版本标签，下载链接不依赖 GitHub API。
async function latestReleaseTag() {
  const response = await fetch('https://api.github.com/repos/song-cc-rock/PiLite/releases/latest')
  if (!response.ok) return
  const release = await response.json()
  const tag = release.tag_name
  if (!/^v\d+\.\d+\.\d+$/.test(tag)) return
  document.querySelector('#release').textContent = tag
}
latestReleaseTag().catch(() => {})
