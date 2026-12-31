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
