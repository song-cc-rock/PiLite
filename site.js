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
  document.title = 'PiLite · A Windows client for the pi coding agent'
  document.querySelector('meta[name=description]').content = 'A lightweight Windows desktop client for pi. Chat, review Git changes and edit project files in one window.'
  document.querySelectorAll('[data-en]').forEach(el => { el.textContent = el.dataset.en })
  language.textContent = '中文'
  language.lang = language.hreflang = 'zh-CN'
  language.href = '?lang=zh'
  screenButton.querySelector('img').alt = 'PiLite workspace. Click to enlarge.'
  viewer.querySelector('button').setAttribute('aria-label', 'Close')
}

const captions = english ? [
  'Projects, conversations and files in a single window. Select a view or click the screenshot to zoom.',
  'Find recent conversations grouped by project.',
  'Review tool calls and release details in the conversation.',
  'Browse the project tree and check the current Git branch.'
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

// 未获得有效发布信息时保留 GitHub 正式版入口，限流不影响下载。
async function latestInstaller() {
  const response = await fetch('https://api.github.com/repos/song-cc-rock/PiLite/releases/latest')
  if (!response.ok) return
  const release = await response.json()
  const tag = release.tag_name
  if (!/^v\d+\.\d+\.\d+$/.test(tag)) return
  const name = 'PiLite-' + tag.slice(1) + '-win-x64-setup.exe'
  if (!release.assets.some(file => file.name === name && file.state === 'uploaded')) return
  document.querySelectorAll('.download').forEach(link => {
    link.href = 'https://github.com/song-cc-rock/PiLite/releases/download/' + tag + '/' + name
  })
  document.querySelector('#release').textContent = tag
}
latestInstaller().catch(() => {})
