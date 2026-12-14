// Spec: 03_UI_UX_SPEC. Treat assistant output as formatted text, never as HTML or embedded media.
import Markdown from 'react-markdown'

/** Allows readable Markdown and explicit web links without loading external images. */
export default function ChatMarkdown({ text, sourceUrls }: { text: string; sourceUrls?: string[] }) {
  return <Markdown skipHtml disallowedElements={['img', 'input']} unwrapDisallowed
    urlTransform={url => sourceUrls ? (sourceUrls.includes(url) && (/^https:\/\/github\.com\//.test(url) || url.startsWith('/projects/')) ? url : undefined)
      : /^https?:\/\//i.test(url) ? url : undefined}
    components={{ a: ({ href, children }) => href ? <a href={href} target="_blank" rel="noreferrer">{children}</a> : <span>{children}</span> }}
  >{text}</Markdown>
}
