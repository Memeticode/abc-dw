import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { errorsOf, latestOf, reportKeys, saveReport, type ReportDefinition } from '../../api/reports'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { ReportErrors } from './ReportErrors'

/**
 * Asks why before a report is saved, and saves it. A report that does not hold is refused
 * with everything that is wrong with it, and one that someone else changed in the meantime
 * is refused with the way to read it again: the dialog then stays open with those words.
 */
export function SaveReportDialog({
  id,
  definition,
  basedOn,
  onClose,
  onSaved,
  onReadAgain,
}: {
  /** The report that is saved: the one that was opened, or the ID the definition gives a report that is to be new. */
  id: string
  definition: ReportDefinition
  /** The revision the definition was made from, or null for a report that is to be new. */
  basedOn: number | null
  onClose: () => void
  onSaved: (id: string) => void
  /** Reads the kept report again in place of what was written here, when it changed in the meantime. */
  onReadAgain?: () => void
}) {
  const formId = useId()
  const queryClient = useQueryClient()
  const [why, setWhy] = useState('')
  const saving = useMutation({
    mutationFn: () => saveReport(id, definition, basedOn, why),
    onSuccess: async (saved) => {
      onSaved(saved.id)
      await queryClient.invalidateQueries({ queryKey: reportKeys.all })
    },
  })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    saving.mutate()
  }

  const errors = errorsOf(saving.error)
  const latest = latestOf(saving.error)
  return (
    <Dialog title={basedOn === null ? 'Save the new report' : `Save report ${id}`} onClose={onClose}>
      <form className="dialog-form" onSubmit={submit}>
        <div className="dialog-body">
          <p>
            {basedOn === null
              ? 'The report is kept from now on, under the ID its definition gives it, which cannot be changed later.'
              : `What is written becomes revision ${basedOn + 1} of the report. What it said before stays in its history.`}
          </p>
          <div className="field comment-field">
            <label htmlFor={`${formId}-why`}>
              <span>Why</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-why`}
              rows={2}
              maxLength={2000}
              placeholder="Why it is saved. It is kept in its history."
              value={why}
              autoFocus
              onChange={(event) => setWhy(event.target.value)}
            />
          </div>
          {saving.isError &&
            (errors.length > 0 ? (
              <ReportErrors errors={errors} says="The report does not hold, so it was not saved:" />
            ) : (
              <ErrorNote error={saving.error} />
            ))}
          {latest !== null && onReadAgain && (
            <button type="button" className="button small" onClick={onReadAgain}>
              Read revision {latest} in place of what is written here
            </button>
          )}
        </div>
        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={saving.isPending}>
            {saving.isPending ? 'Saving…' : 'Save report'}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
