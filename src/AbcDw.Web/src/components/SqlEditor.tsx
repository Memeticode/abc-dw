import {
  autocompletion,
  closeBrackets,
  closeBracketsKeymap,
  completionKeymap,
} from '@codemirror/autocomplete'
import { defaultKeymap, history, historyKeymap } from '@codemirror/commands'
import { MSSQL, PostgreSQL, sql, type SQLNamespace } from '@codemirror/lang-sql'
import { setDiagnostics } from '@codemirror/lint'
import { bracketMatching, HighlightStyle, indentOnInput, syntaxHighlighting } from '@codemirror/language'
import { Compartment, EditorState } from '@codemirror/state'
import {
  drawSelection,
  EditorView,
  highlightActiveLine,
  highlightActiveLineGutter,
  keymap,
  lineNumbers,
  placeholder as placeholderText,
} from '@codemirror/view'
import { tags } from '@lezer/highlight'
import { useEffect, useRef } from 'react'
import { editorLook } from './editorLook'
import { layOutSql } from './sqlFormat'

// A box to write SQL in: numbered lines, coloured SQL, a list of words and names to choose from while typing,
// and a mark under the part the database could not read.

/** The colours of the SQL. They are variables of the page, so they follow its light and dark looks. */
const colours = HighlightStyle.define([
  { tag: tags.keyword, color: 'var(--code-keyword)' },
  { tag: [tags.string, tags.special(tags.string)], color: 'var(--code-string)' },
  { tag: [tags.number, tags.bool, tags.null], color: 'var(--code-number)' },
  { tag: [tags.lineComment, tags.blockComment], color: 'var(--code-comment)', fontStyle: 'italic' },
  { tag: [tags.typeName, tags.standard(tags.name)], color: 'var(--code-type)' },
  { tag: tags.operator, color: 'var(--code-operator)' },
])

/** A table or view the SQL can read, to offer by name while typing. */
export interface SqlEditorTable {
  schema: string
  name: string
  /** What it is, in a few words, shown beside its name in the list. */
  detail: string
  columns: { name: string; detail: string }[]
}

/** A part of the SQL that the database could not read. */
export interface SqlEditorFault {
  from: number
  to: number
  message: string
}

/** The names to offer, as the SQL language of the editor takes them: schemas, the tables of each, the columns of each. */
function namespace(tables: readonly SqlEditorTable[]): SQLNamespace {
  const schemas: Record<string, Record<string, SQLNamespace>> = {}
  for (const table of tables) {
    schemas[table.schema] ??= {}
    schemas[table.schema][table.name] = {
      self: { label: table.name, type: 'class', detail: table.detail },
      // Columns are offered in the order the table has them, as far as the list can be told to: it knows 99 places.
      children: table.columns.map((column, index) => ({
        label: column.name,
        type: 'property',
        detail: column.detail,
        boost: Math.max(-99, -index),
      })),
    }
  }
  return Object.fromEntries(
    Object.entries(schemas).map(([schema, children]) => [
      schema,
      { self: { label: schema, type: 'namespace', detail: 'schema' }, children },
    ]),
  )
}

/**
 * The words and rules of the SQL an engine speaks, with the names that can be read. An engine
 * not known here gets standard SQL.
 */
function language(engine: string | undefined, tables: readonly SqlEditorTable[]) {
  const dialect = engine === 'PostgreSQL' ? PostgreSQL : engine === 'SQL Server' ? MSSQL : undefined
  return sql({ dialect, upperCaseKeywords: true, schema: namespace(tables) })
}

/** No names to offer. One list for every editor without names, so nothing is set up again for it. */
const noTables: readonly SqlEditorTable[] = []

interface SqlEditorProps {
  value: string
  onChange: (value: string) => void
  /** The id of the element that names the box, which is what a screen reader reads out for it. */
  labelledBy: string
  /** The engine the SQL is for, as the API names it. Its keywords and functions are the ones offered. */
  engine?: string
  /**
   * What the SQL can read. A schema is offered among the keywords, its tables after the schema
   * and a dot, and the columns of a table after its name, or the name it is given in FROM, and
   * a dot. The list has to stay the same one from render to render while nothing in it changes.
   */
  tables?: readonly SqlEditorTable[]
  /**
   * The part of the SQL the database could not read, with what it said: it is underlined, shown,
   * and says why when pointed at. The places count characters of the value from zero. Null when
   * there is nothing to mark, which is also what it has to become once the SQL is another.
   */
  fault?: SqlEditorFault | null
  placeholder?: string
}

/**
 * A box to write SQL in. Ctrl+Space opens the list of words, which also opens by itself while typing.
 * Shift+Alt+F lays the SQL out over lines, with its keywords in capitals, as one change that Ctrl+Z
 * takes back. SQL that cannot be laid out is left as it is. Tab moves on to the next field, as it
 * does everywhere else on the page.
 */
export function SqlEditor({
  value,
  onChange,
  labelledBy,
  engine,
  tables = noTables,
  fault = null,
  placeholder,
}: SqlEditorProps) {
  const host = useRef<HTMLDivElement>(null)
  const view = useRef<EditorView | null>(null)
  const changed = useRef(onChange)
  const languagePart = useRef(new Compartment())
  const engineNow = useRef(engine)

  useEffect(() => {
    changed.current = onChange
  }, [onChange])

  useEffect(() => {
    engineNow.current = engine
  }, [engine])

  // The editor is made once. What changes afterwards is passed to it by the effects below.
  useEffect(() => {
    const made = new EditorView({
      parent: host.current!,
      state: EditorState.create({
        doc: value,
        extensions: [
          lineNumbers(),
          highlightActiveLineGutter(),
          highlightActiveLine(),
          history(),
          drawSelection(),
          indentOnInput(),
          bracketMatching(),
          closeBrackets(),
          autocompletion(),
          syntaxHighlighting(colours),
          languagePart.current.of(language(engine, tables)),
          keymap.of([
            {
              key: 'Shift-Alt-f',
              run: (editor) => {
                const written = editor.state.doc.toString()
                void layOutSql(written, engineNow.current).then((laidOut) => {
                  // What was written meanwhile is not written over.
                  if (laidOut.sql === undefined || laidOut.sql === written || editor.state.doc.toString() !== written) return
                  editor.dispatch({ changes: { from: 0, to: written.length, insert: laidOut.sql }, userEvent: 'input.format' })
                })
                return true
              },
            },
            ...closeBracketsKeymap,
            ...defaultKeymap,
            ...historyKeymap,
            ...completionKeymap,
          ]),
          EditorView.contentAttributes.of({ 'aria-labelledby': labelledBy, spellcheck: 'false' }),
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
    // oxlint-disable-next-line react-hooks/exhaustive-deps -- made once; later values reach it below
  }, [])

  useEffect(() => {
    view.current?.dispatch({ effects: languagePart.current.reconfigure(language(engine, tables)) })
  }, [engine, tables])

  // A value set from outside, such as when a transformation's SQL has been read, replaces what the box holds.
  useEffect(() => {
    const current = view.current
    if (current === null || current.state.doc.toString() === value) return
    current.dispatch({ changes: { from: 0, to: current.state.doc.length, insert: value } })
  }, [value])

  // After the value, so the places are those of the SQL the box holds.
  useEffect(() => {
    const current = view.current
    if (current === null) return
    const length = current.state.doc.length
    const marked = fault !== null && fault.from < length
    current.dispatch(
      setDiagnostics(
        current.state,
        marked
          ? [{ from: fault.from, to: Math.min(Math.max(fault.to, fault.from + 1), length), severity: 'error', message: fault.message }]
          : [],
      ),
    )
    if (marked) current.dispatch({ effects: EditorView.scrollIntoView(fault.from, { y: 'nearest' }) })
  }, [fault])

  return <div ref={host} className="sql-editor" />
}
