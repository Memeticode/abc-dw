import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import {
  listDependents,
  ontologyKeys,
  previewRemoveObject,
  removeObject,
  type OntologyDependent,
  type OntologyObject,
} from '../../api/ontology'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { ObjectLink } from './ObjectLink'
import { kindWord, relatedBy } from './ontologyText'

/** What a definition that names an object says of it, after the name of the object that says it. */
function saysOf(dependent: OntologyDependent, id: string): string {
  switch (dependent.kind) {
    case 'Subset':
      return 'is a subset of it'
    case 'Relation':
      return dependent.from === id && dependent.to === id
        ? 'runs from it to itself'
        : dependent.from === id
          ? 'runs from it'
          : 'runs to it'
    case 'RuleSubject':
      return 'is about it'
    default:
      return 'refers to it'
  }
}

interface RemoveObjectDialogProps {
  object: OntologyObject
  onClose: () => void
  /** Called once it has been removed. */
  onDone: () => void
}

/**
 * Removes an object, once it is shown what that does. An object that other definitions name
 * cannot be removed, and nothing is removed along with it. So the dialog first asks what names
 * it, and when something does, it lists that, each with the way to it, and offers no removal:
 * those are to be changed or removed first.
 */
export function RemoveObjectDialog({ object, onClose, onDone }: RemoveObjectDialogProps) {
  const queryClient = useQueryClient()
  const formId = useId()
  const [comment, setComment] = useState('')
  const { id, kind } = object.definition
  const word = kindWord[kind]
  const title = `Remove ${word} ${id}`

  // What names it is asked for each time the dialog opens: it is what decides whether it can go.
  const dependents = useQuery({
    queryKey: ontologyKeys.dependents(id),
    queryFn: () => listDependents(id),
    staleTime: 0,
    gcTime: 0,
  })

  if (dependents.data === undefined || dependents.data.dependents.length > 0) {
    const named = relatedBy(dependents.data?.related ?? [])
    return (
      <Dialog title={title} onClose={onClose} wide>
        <div className="dialog-body">
          {dependents.isPending ? (
            <Loading label="Looking at what names it…" />
          ) : dependents.isError ? (
            <ErrorNote error={dependents.error} onRetry={() => dependents.refetch()} />
          ) : (
            <>
              <p>
                <strong>The {word} cannot be removed while other definitions name it.</strong> Nothing is removed along
                with an object, so each of these has to be changed or removed first:
              </p>
              <ul className="in-the-way">
                {dependents.data.dependents.map((dependent) => (
                  <li key={`${dependent.kind}/${dependent.definedBy}`}>
                    <ObjectLink of={named(dependent.definedBy)} /> {saysOf(dependent, id)}
                  </li>
                ))}
              </ul>
            </>
          )}
        </div>
        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Close
          </button>
        </footer>
      </Dialog>
    )
  }

  return (
    <ConfirmChangeDialog
      title={title}
      confirmLabel={`Remove ${word}`}
      danger
      // The revision is the one that is looked at, so a change made meanwhile is not removed unseen.
      preview={() => previewRemoveObject(id, object.revision, null)}
      apply={() => removeObject(id, object.revision, comment.trim() === '' ? null : comment.trim())}
      onClose={onClose}
      onDone={() => {
        void queryClient.invalidateQueries({ queryKey: ontologyKeys.all })
        onDone()
      }}
    >
      <p>
        The {word} is taken out of the ontology. Its ID stays its own and its history is kept, so it can be registered
        again later. Nothing else is removed along with it.
      </p>

      <div className="field">
        <label htmlFor={`${formId}-comment`}>
          <span>Why</span>
          <span className="field-kind">Optional</span>
        </label>
        <textarea
          id={`${formId}-comment`}
          rows={2}
          maxLength={2000}
          placeholder="Why it is removed. It is kept in its history."
          value={comment}
          onChange={(event) => setComment(event.target.value)}
        />
      </div>
    </ConfirmChangeDialog>
  )
}
