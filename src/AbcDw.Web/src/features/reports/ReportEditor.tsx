import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { describeReport, reportKeys, type ReportCheck, type ReportDefinition, type ReportError } from '../../api/reports'
import { ErrorNote } from '../../components/Feedback'
import { Section } from '../../components/Section'
import { discardDraft, keepDraft, useReportDraft } from './drafts'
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
 * Why what is written cannot be sent to be saved as the report that was opened, or as a new
 * one: the ID it says is not the ID it would be saved under. Null when it can.
 */
function misnamed(definition: ReportDefinition, id: string | null): ReportError | null {
  const said: unknown = definition.id
  if (id === null) {
    return typeof said === 'string' && said !== ''
      ? null
      : { code: 'MissingId', path: '$.id', message: 'A new report is kept under the ID its definition gives it. Write one.' }
  }

  return said === id
    ? null
    : {
        code: 'IdChanged',
        path: '$.id',
        message:
          `The definition says the ID ${typeof said === 'string' ? `'${said}'` : 'of no report'}, and the report that was opened is '${id}'. ` +
          'The ID of a report cannot be changed, and what is written here is not saved over another report. ' +
          'Put the ID back, or write a new report with what is written here.',
      }
}

/**
 * A report as it is written, to be changed by hand: checked against the semantic layer,
 * looked at as it would be shown, and saved. Nothing is kept until it is saved, and what is
 * looked at is read from the data for whoever looks, as a kept report is.
 *
 * What is written and not saved stays written while the browser tab is open, with the
 * revision it was written from. When the report is saved again by someone else in the
 * meantime, what is written here is still of the revision before: it says so, and is never
 * saved over theirs.
 */
export function ReportEditor({
  id,
  startsAs,
  basedOn,
  onSaved,
}: {
  /** The report that was opened, which is the one a save changes. Null for a report that is to be new. */
  id: string | null
  /** The report as it is kept now, as text, or what a new report starts as. */
  startsAs: string
  /** The revision the report is at now, or null for a report that is to be new. */
  basedOn: number | null
  onSaved: (id: string) => void
}) {
  const queryClient = useQueryClient()
  const draft = useReportDraft(id)
  const text = draft?.text ?? startsAs
  /** The revision what is written was made from: the one it was first changed at, which stays when the report moves on. */
  const madeFrom = draft === undefined ? basedOn : draft.basedOn
  const isBehind = madeFrom !== basedOn
  const [unreadable, setUnreadable] = useState<string | null>(null)
  const [unsendable, setUnsendable] = useState<ReportError | null>(null)
  const [checked, setChecked] = useState<ReportCheck | null>(null)
  const [preview, setPreview] = useState<{ definition: ReportDefinition; key: string } | null>(null)
  const [saving, setSaving] = useState<ReportDefinition | null>(null)
  const check = useMutation({ mutationFn: describeReport, onSuccess: setChecked })

  const clear = () => {
    setUnreadable(null)
    setUnsendable(null)
    setChecked(null)
    check.reset()
  }

  /** The definition that is written, with what was found of an earlier one cleared away, or null when it is none. */
  const read = (): ReportDefinition | null => {
    const parsed = parse(text)
    clear()
    setUnreadable('unreadable' in parsed ? parsed.unreadable : null)
    return 'definition' in parsed ? parsed.definition : null
  }

  const change = (written: string) => {
    clear()

    // Written back to what is kept, of the revision it is kept at, nothing is unsaved any more.
    if (!isBehind && written === startsAs) discardDraft(id)
    else keepDraft(id, { text: written, basedOn: madeFrom })
  }

  const discard = () => {
    clear()
    setPreview(null)
    discardDraft(id)
  }

  return (
    <div className="tab-content scroll report-editor">
      <p className="tab-note muted">
        The report as it is written. Check it against the semantic layer, look at what it shows, and save it. Nothing is
        kept until it is saved, and what is written here stays written while this browser tab is open.
      </p>
      {isBehind && (
        <div className="note warning" role="status">
          <p>
            This was written from revision {madeFrom}, and the report is at revision {basedOn} now: it was saved again in
            the meantime. What is written here is not saved over that. Keep what you need of it, and discard it to read the
            report as it is now.
          </p>
        </div>
      )}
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
            if (definition === null) return
            const refusal = misnamed(definition, id)
            if (refusal === null) setSaving(definition)
            else setUnsendable(refusal)
          }}
        >
          Save…
        </button>
        {draft !== undefined && (
          <button type="button" className="button" onClick={discard}>
            Discard what was written
          </button>
        )}
      </div>

      {unreadable !== null && (
        <div className="note error" role="alert">
          <p>{unreadable}</p>
        </div>
      )}
      {unsendable !== null && <ReportErrors errors={[unsendable]} says="It was not sent to be saved:" />}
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
          id={id ?? saving.id}
          definition={saving}
          basedOn={madeFrom}
          onClose={() => setSaving(null)}
          onSaved={(saved) => {
            setSaving(null)
            discardDraft(id)
            onSaved(saved)
          }}
          onReadAgain={
            id === null
              ? undefined
              : () => {
                  setSaving(null)
                  discard()
                  void queryClient.invalidateQueries({ queryKey: reportKeys.one(id) })
                }
          }
        />
      )}
    </div>
  )
}
