import { useId, useState } from 'react'
import type { NewTransformationConstraint, TransformationColumn, TransformationConstraintKind } from '../../api/transformations'
import { Dialog } from '../../components/Dialog'
import { AddCheckForm } from '../referenceData/AddCheckForm'
import { UniqueColumnsForm } from './UniqueColumnsForm'

const kindLabels: Record<TransformationConstraintKind, string> = { Unique: 'Unique', Check: 'Check' }

interface AddTransformationConstraintDialogProps {
  /** The columns of the transformation's table, its identity key among them when it has one. */
  columns: Pick<TransformationColumn, 'name' | 'dataKind' | 'maxLength'>[]
  onClose: () => void
  /** Called with the constraint the user asks for, which is then shown and confirmed. */
  onReview: (constraint: NewTransformationConstraint) => void
}

/**
 * The dialog for adding a constraint to the table of a transformation: first which kind,
 * columns that are unique together or a check every row meets, and then the form for that
 * kind. A key is not among them: the table has its key, and its merge key, from the start.
 */
export function AddTransformationConstraintDialog({ columns, onClose, onReview }: AddTransformationConstraintDialogProps) {
  const kindId = useId()
  const [kind, setKind] = useState<TransformationConstraintKind>('Unique')

  const choice = (
    <div className="field">
      <span className="field-label" id={kindId}>
        Kind
      </span>
      <div className="choice" role="group" aria-labelledby={kindId}>
        {(Object.keys(kindLabels) as TransformationConstraintKind[]).map((each) => (
          <button key={each} type="button" aria-pressed={kind === each} onClick={() => setKind(each)}>
            {kindLabels[each]}
          </button>
        ))}
      </div>
    </div>
  )

  return (
    <Dialog title="Add a constraint" onClose={onClose}>
      {kind === 'Unique' ? (
        <UniqueColumnsForm
          columns={columns}
          before={choice}
          onClose={onClose}
          onReview={(names) => onReview({ kind: 'Unique', columns: names })}
        />
      ) : (
        <AddCheckForm
          reference={{ columns }}
          before={choice}
          toRequireAValue=""
          onClose={onClose}
          onReview={(condition) => onReview({ kind: 'Check', condition })}
        />
      )}
    </Dialog>
  )
}
