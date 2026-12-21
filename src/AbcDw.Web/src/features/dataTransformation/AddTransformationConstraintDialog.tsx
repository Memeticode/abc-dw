import { useId, useState } from 'react'
import type { NewTransformationConstraint, TransformationColumn, TransformationConstraintKind } from '../../api/transformations'
import { Dialog } from '../../components/Dialog'
import { AddCheckForm } from '../referenceData/AddCheckForm'
import { constraintKindLabels } from './constraintText'
import { ForeignKeyForm } from './ForeignKeyForm'
import { UniqueColumnsForm } from './UniqueColumnsForm'

interface AddTransformationConstraintDialogProps {
  /** The transformation whose table is to have the constraint. */
  transformationId: string
  /** The columns of the transformation's table, its identity key among them when it has one. */
  columns: Pick<TransformationColumn, 'name' | 'dataKind' | 'maxLength' | 'precision' | 'scale'>[]
  onClose: () => void
  /** Called with the constraint the user asks for, which is then shown and confirmed. */
  onReview: (constraint: NewTransformationConstraint) => void
}

/**
 * The dialog for adding a constraint to the table of a transformation: first which kind,
 * columns that are unique together, a check every row meets, or a foreign key to a reference
 * or another transformation, and then the form for that kind. A key is not among them: the
 * table has its key, and its merge key, from the start.
 */
export function AddTransformationConstraintDialog({
  transformationId,
  columns,
  onClose,
  onReview,
}: AddTransformationConstraintDialogProps) {
  const kindId = useId()
  const [kind, setKind] = useState<TransformationConstraintKind>('Unique')

  const choice = (
    <div className="field">
      <span className="field-label" id={kindId}>
        Kind
      </span>
      <div className="choice" role="group" aria-labelledby={kindId}>
        {(Object.keys(constraintKindLabels) as TransformationConstraintKind[]).map((each) => (
          <button key={each} type="button" aria-pressed={kind === each} onClick={() => setKind(each)}>
            {constraintKindLabels[each]}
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
      ) : kind === 'ForeignKey' ? (
        <ForeignKeyForm
          transformationId={transformationId}
          columns={columns}
          before={choice}
          onClose={onClose}
          onReview={onReview}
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
