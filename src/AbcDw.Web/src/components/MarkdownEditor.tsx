import { defaultKeymap, history, historyKeymap } from '@codemirror/commands'
import { markdown, markdownLanguage } from '@codemirror/lang-markdown'
import { HighlightStyle, syntaxHighlighting } from '@codemirror/language'
import { EditorState } from '@codemirror/state'
import { drawSelection, EditorView, keymap, placeholder as placeholderText } from '@codemirror/view'
import { tags } from '@lezer/highlight'
import { useEffect, useRef } from 'react'
import { editorLook } from './editorLook'

// A box to write Markdown in: what is typed stays as it was typed, and its headings, emphasis,
// links, and code are told apart by weight and colour.

/** How the parts of Markdown are told apart. The colours are variables of the page, so they follow its light and dark looks. */
const colours = HighlightStyle.define([
  { tag: tags.heading, color: 'var(--code-keyword)', fontWeight: '600' },
  { tag: tags.strong, fontWeight: '600' },
  { tag: tags.emphasis, fontStyle: 'italic' },
  { tag: tags.strikethrough, textDecoration: 'line-through' },
  { tag: [tags.link, tags.url], color: 'var(--code-type)' },
  { tag: tags.monospace, color: 'var(--code-string)' },
  { tag: tags.quote, color: 'var(--code-comment)', fontStyle: 'italic' },
  { tag: [tags.processingInstruction, tags.contentSeparator, tags.meta], color: 'var(--code-operator)' },
])

interface MarkdownEditorProps {
  value: string
  onChange: (value: string) => void
  /** The id of the element that names the box, which is what a screen reader reads out for it. */
  labelledBy: string
  placeholder?: string
}

/**
 * A box to write Markdown in. A line that is longer than the box goes on underneath, and Enter
 * in a list starts its next item. Tab moves on to the next field, as it does everywhere else
 * on the page.
 */
export function MarkdownEditor({ value, onChange, labelledBy, placeholder }: MarkdownEditorProps) {
  const host = useRef<HTMLDivElement>(null)
  const view = useRef<EditorView | null>(null)
  const changed = useRef(onChange)

  useEffect(() => {
    changed.current = onChange
  }, [onChange])

  // The editor is made once. A value that changes afterwards is passed to it by the effect below.
  useEffect(() => {
    const made = new EditorView({
      parent: host.current!,
      state: EditorState.create({
        doc: value,
        extensions: [
          history(),
          drawSelection(),
          EditorView.lineWrapping,
          // The Markdown of the reader: tables, struck-through text, and lists to tick as well.
          markdown({ base: markdownLanguage }),
          syntaxHighlighting(colours),
          keymap.of([...defaultKeymap, ...historyKeymap]),
          // It holds sentences, so the browser may check their spelling, which it does not for SQL.
          EditorView.contentAttributes.of({ 'aria-labelledby': labelledBy, spellcheck: 'true' }),
          placeholderText(placeholder ?? ''),
          editorLook,
          EditorView.updateListener.of((update) => {
            if (update.docChanged) changed.current(update.state.doc.toString())
          }),
        ],
      }),
    })
    view.current = made
    return () => {
      made.destroy()
      view.current = null
    }
    // oxlint-disable-next-line react-hooks/exhaustive-deps -- made once; a later value reaches it below
  }, [])

  // A value set from outside, such as when the form starts again from what is registered, replaces what the box holds.
  useEffect(() => {
    const current = view.current
    if (current === null || current.state.doc.toString() === value) return
    current.dispatch({ changes: { from: 0, to: current.state.doc.length, insert: value } })
  }, [value])

  return <div ref={host} className="markdown-editor" />
}
