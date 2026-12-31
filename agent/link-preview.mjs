import { Parser } from 'htmlparser2'
import { download, publicUrl } from './web.mjs'

// Parse only inert metadata. Do not render a remote document, run scripts,
// follow refresh tags, or load favicons/tracking pixels from the page.
function metadata(html) {
  const fields = new Map()
  let title = '', inTitle = false
  const parser = new Parser({
    onopentag(tag, attrs) {
      if (tag === 'body') return parser.pause()
      if (tag === 'title') inTitle = true
      if (tag !== 'meta') return
      const key = (attrs.property || attrs.name || '').toLowerCase()
      if (attrs.content && !fields.has(key)) fields.set(key, attrs.content.trim())
    },
    ontext(text) { if (inTitle && title.length < 512) title += text },
    onclosetag(tag) {
      if (tag === 'title') inTitle = false
      if (tag === 'head') parser.pause()
    },
  })
  parser.end(html)
  const field = name => fields.get('og:' + name) || fields.get('twitter:' + name) || fields.get(name)
  const plain = (text, limit) => text.replace(/[\u0000-\u001f\u007f\u202a-\u202e\u2066-\u2069]/g, ' ').replace(/\s+/g, ' ').trim().slice(0, limit)
  return {
    title: plain(field('title') || title, 180),
    description: plain(field('description') || '', 360),
    image: field('image') || fields.get('og:image:url'),
  }
}

export async function preview(address) {
  const url = publicUrl(address)
  if (url.href.length > 4096 || url.search || !url.hostname.includes('.')) throw Error('Not a public preview')
  url.hash = ''
  const signal = AbortSignal.timeout(7000)
  const page = await download(url, signal, 'head', next => url.protocol !== 'https:' || next.protocol === 'https:')
  const { title, description, image } = metadata(page.text)
  const result = { title, description }
  // Only the page's own origin (and GitHub's card hosts), including redirects.
  const allowed = next => next.origin === page.url.origin || (page.url.origin === 'https://github.com' &&
    ['https://opengraph.githubassets.com', 'https://repository-images.githubusercontent.com'].includes(next.origin))
  if (image && image.length <= 4096) {
    try {
      result.image = await download(publicUrl(image, page.url), AbortSignal.any([signal, AbortSignal.timeout(3000)]), 'image', allowed)
    } catch { /* Missing/blocked images should not hide the title and description. */ }
  }
  return result
}

if (import.meta.main) {
  try {
    process.stdout.write(JSON.stringify(await preview(process.argv[2])))
  } catch {
    process.exitCode = 1
  }
}
