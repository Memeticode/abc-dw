import { useId, useState, type FormEvent, type ReactNode } from 'react'
import type { Preview } from '../api/preview'
import { maxDescriptionLength } from '../api/references'
import { commentToSend } from '../features/referenceData/values'
import { ConfirmChangeDialog } from './ConfirmChangeDialog'
import { Dialog } from './Dialog'
import { useAllowed } from '../shell/session'
import { PencilIcon } from './icons'

interface DescriptionPanelProps {
  /** The ID of what is described, as the titles of the dialogs name it. */
  subject: string
  /** What is described, as a word in sentences, such as `reference` or `dataset`. */
  noun: string
  description: string | null
  /** What the description is to say, which the box shows before anything is typed. */
  placeholder: string
  /** Where the description is kept, in a sentence under the box. */
  keptIn: string
  /** What a change is recorded in, with why it was made, such as "the history of the definition". */
  whyIsKeptIn: string
  /**
   * The comment the source keeps with what is described, which is shown under the description
   * and cannot be changed here, and where it is kept, as text. Left out where there is none to have.
   */
  source?: { comment: string | null; keptWith: string }
  /** What the confirmation says beyond the description itself, such as where else it is kept. */
  confirmNote?: ReactNode
  /** Asks the server what giving the description, or taking it away with null, would do. */
  preview: (description: string | null) => Promise<Preview>
  /** Gives the description, or takes it away with null, with why the user said it is changed. */
  apply: (description: string | null, why: string) => Promise<unknown>
  /** Called once the description has been changed. */
  onDone: () => void
}

/**
 * What something holds and what it is for, in a box of its own at the top of what defines it,
 * with the way to change it at the far right, or the way to give it one when it has none. The
 * text stands without a label; only the comment the source keeps of its own, shown under it
 * where there is one, is named. A change is looked over before it is made, and kept with why
 * it was made.
 */
export function DescriptionPanel(props: DescriptionPanelProps) {
  const { subject, noun, description, whyIsKeptIn, source, confirmNote, preview, apply, onDone } = props
  const [editing, setEditing] = useState(false)
  const allowed = useAllowed()
  // The description that is being looked over before it is kept: undefined while there is none, null to take it away.
  const [asked, setAsked] = useState<string | null | undefined>(undefined)

  return (
    <div className="panel facts description-panel" role="group" aria-label="Description">
      {description === null ? (
        allowed.change ? (
          <button type="button" className="link-button" onClick={() => setEditing(true)}>
            Add a description
          </button>
        ) : (
          <p className="muted">It has no description.</p>
        )
      ) : (
        <div className="described">
          <p className="described-text">{description}</p>
          <button
            type="button"
            className="icon-button for-change"
            aria-label="Change the description"
            title="Change the description"
            onClick={() => setEditing(true)}
          >
            <PencilIcon />
          </button>
        </div>
      )}
      {source && source.comment !== null && (
        <dl className="source-comment" title={`Kept with ${source.keptWith}, and can only be changed there`}>
          <dt>Source comment</dt>
          <dd className="described-text">{source.comment}</dd>
        </dl>
      )}

      {editing && <EditDescriptionDialog {...props} onClose={() => setEditing(false)} onReview={setAsked} />}

      {asked !== undefined && (
        <ConfirmChangeDialog
          title={
            asked === null
              ? `Take away the description of ${subject}`
              : description === null
                ? `Describe ${subject}`
                : `Change the description of ${subject}`
          }
          confirmLabel={asked === null ? 'Take description away' : 'Save description'}
          whyIsKeptIn={whyIsKeptIn}
          preview={() => preview(asked)}
          apply={(_, why) => apply(asked, why)}
          onClose={() => setAsked(undefined)}
          onDone={() => {
            setAsked(undefined)
            setEditing(false)
            onDone()
          }}
        >
          {asked === null ? (
            <p>
              The {noun} is left without a description. What it said stays in {whyIsKeptIn}.
            </p>
          ) : (
            <>
              <p>The {noun} is described as:</p>
              <p className="quoted-comment">{asked}</p>
              {confirmNote}
            </>
          )}
        </ConfirmChangeDialog>
      )}
    </div>
  )
}

interface EditDescriptionDialogProps extends DescriptionPanelProps {
  onClose: () => void
  /** Called with the description the user asks for, or null to take it away, which is then shown and confirmed. */
  onReview: (description: string | null) => void
}

/**
 * The form for a description, in plain text, with the source's comment above it where there
 * is one to have. Nothing is changed here: the description is handed on to be looked over first.
 */
function EditDescriptionDialog({
  subject,
  noun,
  description,
  placeholder,
  keptIn,
  whyIsKeptIn,
  source,
  onClose,
  onReview,
}: EditDescriptionDialogProps) {
  const formId = useId()
  const [text, setText] = useState(description ?? '')
  const asked = commentToSend(text)
  const differs = asked !== description

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (differs) {
      onReview(asked)
    }
  }

  return (
    <Dialog title={`Description of ${subject}`} onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          {source && (
            <div className="field">
              <span className="field-label">Source comment</span>
              {source.comment === null ? (
                <p className="field-hint">The source has no comment on it.</p>
              ) : (
                <p className="quoted-comment">{source.comment}</p>
              )}
              <p className="field-hint">
                It is kept with <span className="mono">{source.keptWith}</span>, and can only be changed there.
              </p>
            </div>
          )}

          <div className="field">
            <label htmlFor={`${formId}-description`}>
              <span>Description</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-description`}
              rows={5}
              maxLength={maxDescriptionLength}
              placeholder={placeholder}
              aria-describedby={`${formId}-description-hint`}
              value={text}
              autoFocus
              onChange={(event) => setText(event.target.value)}
            />
            <p className="field-hint" id={`${formId}-description-hint`}>
              Plain text, up to {maxDescriptionLength.toLocaleString()} characters. {keptIn}
            </p>
          </div>

          {description !== null && asked === null && (
            <p className="field-hint">
              An empty description takes the {noun}'s away. What it said stays in {whyIsKeptIn}.
            </p>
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
