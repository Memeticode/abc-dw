import { useId, useState, type FormEvent } from 'react'
import type { DatasetColumn } from '../../api/dataSources'
import { maxColumnCommentLength } from '../../api/references'
import { Dialog } from '../../components/Dialog'
import { commentToSend } from '../referenceData/values'

interface EditColumnCommentDialogProps {
  column: DatasetColumn
  /** The table or view that supplies the rows, as text: where the source's comment is kept. */
  backing: string
  onClose: () => void
  /** Called with the comment the user asks for, or null to take it away, which is then shown and confirmed. */
  onReview: (text: string | null) => void
}

/**
 * The form for the users' own comment on a column of a dataset. The source's comment is shown
 * above it, and cannot be changed here: it is kept where the rows are. Nothing is changed here
 * either: the comment is handed on to be looked over first.
 */
export function EditColumnCommentDialog({ column, backing, onClose, onReview }: EditColumnCommentDialogProps) {
  const formId = useId()
  const [text, setText] = useState(column.comment ?? '')
  const asked = commentToSend(text)
  const differs = asked !== column.comment

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (differs) {
      onReview(asked)
    }
  }

  return (
    <Dialog title={`Comment on ${column.name}`} onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <div className="field">
            <span className="field-label">Source comment</span>
            {column.sourceComment === null ? (
              <p className="field-hint">The source has no comment on this column.</p>
            ) : (
              <p className="quoted-comment">{column.sourceComment}</p>
            )}
            <p className="field-hint">
              It is kept with the column in <span className="mono">{backing}</span>, and can only be changed there.
            </p>
          </div>

          <div className="field">
            <label htmlFor={`${formId}-comment`}>
              <span>User comment</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-comment`}
              rows={4}
              maxLength={maxColumnCommentLength}
              placeholder="What the column holds, in your words. It is kept in AbcDw, with every revision of it."
              value={text}
              autoFocus
              onChange={(event) => setText(event.target.value)}
            />
          </div>

          {column.comment !== null && asked === null && (
            <p className="field-hint">An empty comment takes the column's away. What it said stays in the history.</p>
          )}
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={!differs}>
            Review change
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
