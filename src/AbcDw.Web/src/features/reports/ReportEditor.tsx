import { useMutation } from '@tanstack/react-query'
import { useState } from 'react'
import { describeReport, type ReportCheck, type ReportDefinition } from '../../api/reports'
import { ErrorNote } from '../../components/Feedback'
import { Section } from '../../components/Section'
import { ReportElements } from './ReportElements'
import { ReportErrors } from './ReportErrors'
import { SaveReportDialog } from './SaveReportDialog'

/** What is written, read as JSON: the definition it is, or why it is none. */
function parse(text: string): { definition: ReportDefinition } | { unreadable: string } {
  try {
    const read: unknown = JSON.parse(text)
    return typeof read === 'object' && read !== null && !Array.isArray(read)
      ? { definition: read as ReportDefinition }
      : { unreadable: 'A report is written as an object, with what it says between braces.' }
  } catch (error) {
    return { unreadable: `What is written is no JSON. ${error instanceof Error ? error.message : ''}`.trim() }
  }
}

/**
 * A report as it is written, to be changed by hand: checked against the semantic layer,
 * looked at as it would be shown, and saved. Nothing is kept until it is saved, and what is
 * looked at is read from the data for whoever looks, as a kept report is.
 */
export function ReportEditor({
  startsAs,
  basedOn,
  onSaved,
  onReadAgain,
}: {
  /** What the editor opens on. */
  startsAs: string
  /** The revision what is written was made from, or null for a report that is to be new. */
  basedOn: number | null
  onSaved: (id: string) => void
  /** Reads the kept report again in place of what was written here. */
  onReadAgain?: () => void
}) {
  const [text, setText] = useState(startsAs)
  const [unreadable, setUnreadable] = useState<string | null>(null)
  const [checked, setChecked] = useState<ReportCheck | null>(null)
  const [preview, setPreview] = useState<{ definition: ReportDefinition; key: string } | null>(null)
  const [saving, setSaving] = useState<ReportDefinition | null>(null)
  const check = useMutation({ mutationFn: describeReport, onSuccess: setChecked })

  /** The definition that is written, with what was found of an earlier one cleared away, or null when it is none. */
  const read = (): ReportDefinition | null => {
    const parsed = parse(text)
    setChecked(null)
    check.reset()
    setUnreadable('unreadable' in parsed ? parsed.unreadable : null)
    return 'definition' in parsed ? parsed.definition : null
  }

  const change = (written: string) => {
    setText(written)
    setUnreadable(null)
    setChecked(null)
    check.reset()
  }

  return (
    <div className="tab-content scroll report-editor">
      <p className="tab-note muted">
        The report as it is written. Check it against the semantic layer, look at what it shows, and save it. Nothing is
        kept until it is saved.
      </p>
      <textarea
        className="mono report-definition"
        aria-label="Definition"
        spellCheck={false}
        rows={22}
        value={text}
        onChange={(event) => change(event.target.value)}
      />
      <div className="report-editor-actions">
        <button
          type="button"
          className="button"
          disabled={check.isPending}
          onClick={() => {
            const definition = read()
            if (definition !== null) check.mutate(definition)
          }}
        >
          {check.isPending ? 'Checking…' : 'Check'}
        </button>
        <button
          type="button"
          className="button"
          onClick={() => {
            const definition = read()
            setPreview(definition === null ? null : { definition, key: `written:${text}` })
            if (definition !== null) check.mutate(definition)
          }}
        >
          Preview
        </button>
        <button
          type="button"
          className="button primary"
          onClick={() => {
            const definition = read()
            if (definition !== null) setSaving(definition)
          }}
        >
          Save…
        </button>
        {text !== startsAs && (
          <button type="button" className="button" onClick={() => change(startsAs)}>
            Discard what was written
          </button>
        )}
      </div>

      {unreadable !== null && (
        <div className="note error" role="alert">
          <p>{unreadable}</p>
        </div>
      )}
      {check.isError && <ErrorNote error={check.error} />}
      {checked !== null &&
        (checked.holds ? (
          <div className="note ok" role="status">
            It holds: every value it shows is an output of one of its queries, as the semantic layer is now.
          </div>
        ) : (
          <ReportErrors
            errors={checked.errors}
            says={checked.errors.length === 1 ? 'One thing is wrong with it:' : `${checked.errors.length} things are wrong with it:`}
          />
        ))}

      {preview !== null && (
        <Section title="Preview">
          <ReportElements definition={preview.definition} source={{ definition: preview.definition }} sourceKey={preview.key} />
        </Section>
      )}

      {saving !== null && (
        <SaveReportDialog
          definition={saving}
          basedOn={basedOn}
          onClose={() => setSaving(null)}
          onSaved={(id) => {
            setSaving(null)
            onSaved(id)
          }}
          onReadAgain={onReadAgain}
        />
      )}
    </div>
  )
}
