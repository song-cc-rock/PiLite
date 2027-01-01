import { lazy, memo, Suspense } from 'react'
import type { Options } from 'react-markdown'

// Keep the parser and GFM extensions out of a blank window. All three views
// share one import, but still supply their own link and image policies.
const Renderer = lazy(async () => {
  const [{ default: Markdown }, { default: gfm }] = await Promise.all([
    import('react-markdown'), import('remark-gfm'),
  ])
  const plugins = [gfm]
  return { default: (props: Options) => <Markdown {...props} remarkPlugins={plugins} /> }
})

export const Markdown = memo(function Markdown(props: Options) {
  return (
    <Suspense fallback={<span className="ch-text">{props.children}</span>}>
      <Renderer {...props} />
    </Suspense>
  )
})
