import { useId, useState } from 'react'
import type { CheckCondition, NewForeignKey, Reference } from '../../api/references'
import { Dialog } from '../../components/Dialog'
import { AddCheckForm } from './AddCheckForm'
import { AddForeignKeyForm } from './AddForeignKeyForm'

type ConstraintKind = 'foreignKey' | 'check'

const kindLabels: Record<ConstraintKind, string> = { foreignKey: 'Foreign key', check: 'Check' }

interface AddConstraintDialogProps {
  reference: Reference
  onClose: () => void
  /** Called with the foreign key the user asks for, which is then shown and confirmed. */
  onReviewForeignKey: (foreignKey: NewForeignKey) => void
  /** Called with the condition of the check the user asks for, which is then shown and confirmed. */
  onReviewCheck: (condition: CheckCondition) => void
}

/**
 * The dialog for adding a constraint to a reference: first which kind, a foreign key to another
 * reference or a check of its own rows, and then the form for that kind. A key is not among
 * them: a reference has its key from the start.
 */
export function AddConstraintDialog({ reference, onClose, onReviewForeignKey, onReviewCheck }: AddConstraintDialogProps) {
  const kindId = useId()
  const [kind, setKind] = useState<ConstraintKind>('foreignKey')

  const choice = (
    <div className="field">
      <span className="field-label" id={kindId}>
        Kind
      </span>
      <div className="choice" role="group" aria-labelledby={kindId}>
        {(Object.keys(kindLabels) as ConstraintKind[]).map((each) => (
          <button key={each} type="button" aria-pressed={kind === each} onClick={() => setKind(each)}>
            {kindLabels[each]}
          </button>
        ))}
      </div>
    </div>
  )

  return (
    <Dialog title="Add a constraint" onClose={onClose}>
      {kind === 'foreignKey' ? (
        <AddForeignKeyForm reference={reference} before={choice} onClose={onClose} onReview={onReviewForeignKey} />
      ) : (
        <AddCheckForm reference={reference} before={choice} onClose={onClose} onReview={onReviewCheck} />
      )}
    </Dialog>
  )
}
