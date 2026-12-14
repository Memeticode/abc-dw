import { useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import {
  maxDescriptionLength,
  previewSetDescription,
  queryKeys,
  setDescription,
  type Reference,
} from '../../api/references'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { Dialog } from '../../components/Dialog'
import { PencilIcon } from '../../components/icons'
import { commentToSend } from './values'

/**
 * What a reference holds and what it is for, under its ID, with the way to change it beside
 * it, or the way to give it one when it has none. A change is looked over before it is made,
 * and kept in the history of the definition with why it was made.
 */
export function ReferenceDescription({ reference }: { reference: Reference }) {
  const queryClient = useQueryClient()
  const [editing, setEditing] = useState(false)
  // The description that is being looked over before it is kept: undefined while there is none, null to take it away.
  const [asked, setAsked] = useState<string | null | undefined>(undefined)

  return (
    <>
      {reference.description === null ? (
        <button type="button" className="link-button add-description" onClick={() => setEditing(true)}>
          Add a description
        </button>
      ) : (
        <div className="reference-description">
          <p>{reference.description}</p>
          <button
            type="button"
            className="icon-button"
            aria-label="Change the description"
            title="Change the description"
            onClick={() => setEditing(true)}
          >
            <PencilIcon />
          </button>
        </div>
      )}

      {editing && (
        <EditDescriptionDialog reference={reference} onClose={() => setEditing(false)} onReview={setAsked} />
      )}

      {asked !== undefined && (
        <ConfirmChangeDialog
          title={
            asked === null
              ? `Take away the description of ${reference.id}`
              : reference.description === null
                ? `Describe ${reference.id}`
                : `Change the description of ${reference.id}`
          }
          confirmLabel={asked === null ? 'Take description away' : 'Save description'}
          whyIsKeptIn="the history of the definition"
          preview={() => previewSetDescription(reference.id, asked)}
          apply={(_, why) => setDescription(reference.id, asked, why)}
          onClose={() => setAsked(undefined)}
          onDone={() => {
            setAsked(undefined)
            setEditing(false)
            void queryClient.invalidateQueries({ queryKey: queryKeys.reference(reference.id) })
            // The list finds references by their descriptions too.
            void queryClient.invalidateQueries({ queryKey: queryKeys.references, exact: true })
          }}
        >
          {asked === null ? (
            <p>
              The reference is left without a description. What it said stays in the history of its definition.
            </p>
          ) : (
            <>
              <p>The reference is described as:</p>
              <p className="quoted-comment">{asked}</p>
              <p>It is kept as the comment of the reference's table, where other tools can read it too.</p>
            </>
          )}
        </ConfirmChangeDialog>
      )}
    </>
  )
}

interface EditDescriptionDialogProps {
  reference: Reference
  onClose: () => void
  /** Called with the description the user asks for, or null to take it away, which is then shown and confirmed. */
  onReview: (description: string | null) => void
}

/**
 * The form for a reference's description, in plain text. Nothing is changed here: the
 * description is handed on to be looked over first.
 */
function EditDescriptionDialog({ reference, onClose, onReview }: EditDescriptionDialogProps) {
  const formId = useId()
  const [text, setText] = useState(reference.description ?? '')
  const asked = commentToSend(text)
  const differs = asked !== reference.description

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (differs) {
      onReview(asked)
    }
  }

  return (
    <Dialog title={`Description of ${reference.id}`} onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <div className="field">
            <label htmlFor={`${formId}-description`}>
              <span>Description</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-description`}
              rows={5}
              maxLength={maxDescriptionLength}
              placeholder="What the reference holds and what it is for."
              aria-describedby={`${formId}-description-hint`}
              value={text}
              autoFocus
              onChange={(event) => setText(event.target.value)}
            />
            <p className="field-hint" id={`${formId}-description-hint`}>
              Plain text, up to {maxDescriptionLength.toLocaleString()} characters. It is kept in the database as the
              comment of the reference's table.
            </p>
          </div>

          {reference.description !== null && asked === null && (
            <p className="field-hint">
              An empty description takes the reference's away. What it said stays in the history of its definition.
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
