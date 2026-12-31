import assert from "node:assert/strict"
import dns from "node:dns/promises"
import { createRequire, registerHooks } from "node:module"
import { isIP } from "node:net"

// 注册工具、搜索和读取纯文本都不应加载 HTML 解析器。
let loaded = false
const hook = registerHooks({
  resolve(name, context, next) {
    if (name === "html-to-text") loaded = true
    return next(name, context)
  }
})
const { webTools } = await import("../../agent/web.mjs")

const search = query => webTools[0].execute("test", { query })
const read = (url, signal) => webTools[1].execute("test", { url }, signal)
const page = "https://example.org/docs"
const undici = createRequire(new URL('../../agent/package.json', import.meta.url))('undici')
const lookup = dns.lookup, request = undici.fetch
try {
  // 离线验证每一跳的目标地址和正文处理，杜绝测试访问用户网络。
  dns.lookup = async host => [{ address: isIP(host) ? host : host === "lan.example.org" ? "10.0.0.1" : "1.1.1.1" }]
  let hits = 0
  undici.fetch = async (url, { redirect, headers }) => {
    hits++
    assert.equal(redirect, "manual")
    assert.equal(headers.Authorization, undefined)
    if (url.hostname === "freeserp.ai") {
      assert.equal(url.searchParams.get("q"), "中文 & C++")
      return Response.json({ ok: true, results: [{ title: "标题", url: page, snippet: "摘要" }, { url: "javascript:void(0)" }] })
    }
    if (url.pathname === "/jump") return Response.redirect("http://lan.example.org/")
    if (url.pathname === "/loop") return Response.redirect(url)
    if (url.pathname === "/text") return new Response("正文".repeat(9000))
    if (url.pathname === "/large") return new Response("x".repeat(3 * 1024 * 1024 + 1))
    if (url.pathname === "/binary") return new Response("文件", { headers: { "Content-Type": "image/png" } })
    if (url.pathname === "/error") return new Response("", { status: 403 })
    if (url.pathname === "/") return new Response(null, { status: 302, headers: { location: "/docs" } })
    return new Response("<nav>导航</nav><main><script>脚本</script><p>中文 &amp; 正文</p></main>", { headers: { "Content-Type": "text/html" } })
  }

  for (const url of ["file:///test", "http://user:pass@example.org", "http://localhost", "http://127.1",
    "http://2130706433", "http://169.254.169.254", "http://[::1]", "http://[::127.0.0.1]", "http://[::ffff:192.168.1.1]", "https://lan.example.org"])
    await assert.rejects(read(url), /公开|内网/)
  await assert.rejects(read(page, AbortSignal.abort()), { name: "AbortError" })
  await assert.rejects(search("  "), /搜索词/)
  assert.equal(hits, 0)
  await assert.rejects(read("https://example.org/jump"), /内网/)
  assert.equal(hits, 1)
  const results = (await search("中文 & C++")).content[0].text
  assert(results.includes("标题\n" + page + "\n摘要") && !results.includes("javascript:"))
  assert.match((await read("https://example.org/text")).content[0].text, /已截断/)
  assert.equal(loaded, false)
  const text = (await read("https://example.org/")).content[0].text
  assert.equal(loaded, true)
  assert(text.includes(page) && text.includes("中文 & 正文") && !/脚本|导航/.test(text))
  await assert.rejects(read("https://example.org/loop"), /重定向/)
  await assert.rejects(read("https://example.org/error"), /HTTP 403/)
  await assert.rejects(read("https://example.org/binary"), /文本/)
  await assert.rejects(read("https://example.org/large"), /3 MB/)
  const { preview } = await import('../../agent/link-preview.mjs')
  const requested = []
  undici.fetch = async (url, { redirect, headers }) => {
    assert.equal(redirect, 'manual')
    assert.equal(headers.Cookie, undefined)
    requested.push(url.href)
    if (url.pathname === '/jump') return Response.redirect('https://lan.example.org/')
    if (url.pathname === '/card.png') return new Response('photo', { headers: { 'content-type': 'image/png' } })
    if (url.pathname === '/redirect.png') return Response.redirect('https://elsewhere.example.org/bad.png')
    if (url.pathname === '/big.png') return new Response(new Uint8Array(800 * 1024), { headers: { 'content-type': 'image/png' } })
    if (url.pathname === '/active.svg') return new Response('<svg/>', { headers: { 'content-type': 'image/svg+xml' } })
    const image = url.pathname === '/docs' ? './card.png' : url.pathname.slice('/og/'.length)
    return new Response(`<html><head><title>Fallback</title><meta content="A &amp; B" property="og:title">
      <meta name="description" content="Details"><meta property="og:image" content="${image}">
      <script>throw Error()</script></head><body>${'x'.repeat(500000)}</body></html>`, { headers: { 'content-type': 'text/html' } })
  }
  await assert.rejects(preview(page + '?secret=demo'))
  await assert.rejects(preview('http://127.0.0.1/'))
  assert.equal(requested.length, 0)
  await assert.rejects(preview('https://example.org/jump'), /内网/)
  assert.deepEqual(await preview(page + '#fragment'), {
    title: 'A & B', description: 'Details', image: 'data:image/png;base64,cGhvdG8=',
  })
  assert.deepEqual(requested, ['https://example.org/jump', page, 'https://example.org/card.png'])
  for (const image of ['/redirect.png', '/big.png', '/active.svg', 'https://elsewhere.example.org/image.jpg']) {
    const result = await preview('https://example.org/og/' + image)
    assert.equal(result.image, undefined)
    assert.equal(result.title, 'A & B')
  }
  assert(requested.every(value => new URL(value).hostname === 'example.org'))
  console.log("网页工具与链接预览离线验证通过。")
} finally {
  hook.deregister()
  dns.lookup = lookup
  undici.fetch = request
}
