import ReactMarkdown, { type Components } from 'react-markdown'
import remarkGfm from 'remark-gfm'

/**
 * What the parts of the text are shown as. A heading of the text is a heading inside a part of
 * a view, which has headings of its own above it, so the first level of the text is the fourth
 * of the page. A link that leads out of the application opens beside it.
 */
const parts: Components = {
  h1: 'h4',
  h2: 'h5',
  h3: 'h6',
  h4: 'h6',
  h5: 'h6',
  h6: 'h6',
  a: ({ href, children }) =>
    href !== undefined && /^https?:\/\//i.test(href) ? (
      <a href={href} target="_blank" rel="noreferrer">
        {children}
      </a>
    ) : (
      <a href={href}>{children}</a>
    ),
}

/**
 * Shows text that was written in Markdown: headings, lists, tables, links, emphasis, and code.
 * HTML in the text is shown as it was typed and is not made part of the page, and a link
 * leads only to an address of the kinds a page may link to.
 */
export function Markdown({ text }: { text: string }) {
  return (
    <div className="markdown">
      <ReactMarkdown remarkPlugins={[remarkGfm]} components={parts}>
        {text}
      </ReactMarkdown>
    </div>
  )
}
