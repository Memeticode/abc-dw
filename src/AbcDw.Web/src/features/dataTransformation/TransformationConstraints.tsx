import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import {
  addTransformationConstraint,
  dropTransformationConstraint,
  previewAddTransformationConstraint,
  previewDropTransformationConstraint,
  transformationKeys,
  type NewTransformationConstraint,
  type Transformation,
  type TransformationConstraint,
} from '../../api/transformations'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { PlusIcon, TrashIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { AddTransformationConstraintDialog } from './AddTransformationConstraintDialog'
import { constraintKindLabels, describeNewConstraint } from './constraintText'

/**
 * The constraints on the rows of a transformation's table, under their heading: its key and
 * its merge key, which it has from the start and keeps, and the ones it was given, with the
 * ways to add one and to drop one. A constraint is told by what it asks. The name it has in
 * the database is made up by AbcDw and is not shown. Adding and dropping are kept in the
 * history of the transformation, and make no revision: a constraint is no part of what
 * produces the rows. A refresh whose rows would break one fails, and the table stays as it was.
 */
export function TransformationConstraints({ transformation }: { transformation: Transformation }) {
  const queryClient = useQueryClient()
  const { id, identityColumn, mergeKeyColumns } = transformation

  // The form for a constraint to add, which stays open under the confirmation, so that one
  // that cannot be added can be put right without filling the form in again.
  const [choosing, setChoosing] = useState(false)

  // What the user asked for and has yet to confirm.
  const [adding, setAdding] = useState<NewTransformationConstraint | null>(null)
  const [dropping, setDropping] = useState<TransformationConstraint | null>(null)

  const refresh = () => void queryClient.invalidateQueries({ queryKey: transformationKeys.all })

  // A constraint can be about any column of the table, its identity key among them.
  const columns = [
    ...(identityColumn === null
      ? []
      : [{ name: identityColumn, dataKind: 'Int64' as const, maxLength: null, precision: null, scale: null }]),
    ...transformation.columns,
  ]
  const addingWords = adding === null ? '' : describeNewConstraint(adding, columns)

  return (
    <div className="transformation-constraints">
      {/* The dialogs stand outside the part that folds, so that Add opens one while the part is folded. */}
      <Section
        title="Constraints"
        actions={
          <button type="button" className="button small for-change" aria-label="Add a constraint" onClick={() => setChoosing(true)}>
            <PlusIcon />
            Add
          </button>
        }
      >
        <div className="panel">
          <table className="grid plain definition">
            <thead>
              <tr>
                <th scope="col">
                  <span className="th-label">Kind</span>
                </th>
                <th scope="col">
                  <span className="th-label">Columns</span>
                </th>
                <th scope="col">
                  <span className="th-label">Rule</span>
                </th>
                <th scope="col" className="actions">
                  <span className="visually-hidden">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              <tr>
                <td>Primary key</td>
                <td className="mono wrap">{identityColumn ?? mergeKeyColumns.join(', ')}</td>
                <td className="muted">{identityColumn === null ? 'The merge key' : 'The identity key'}</td>
                <td className="actions" />
              </tr>
              {identityColumn !== null && (
                <tr>
                  <td>Unique</td>
                  <td className="mono wrap">{mergeKeyColumns.join(', ')}</td>
                  <td className="muted">The merge key</td>
                  <td className="actions" />
                </tr>
              )}
              {transformation.constraints.map((constraint) => (
                <tr key={constraint.name}>
                  <td>{constraintKindLabels[constraint.kind]}</td>
                  <td className="mono wrap">{constraint.columns.join(', ')}</td>
                  <td className="wrap">{constraint.kind === 'Unique' ? 'No two rows hold the same' : constraint.description}</td>
                  <td className="actions">
                    <button
                      type="button"
                      className="icon-button danger for-change"
                      aria-label={`Drop the constraint that ${constraint.description}`}
                      title="Drop"
                      onClick={() => setDropping(constraint)}
                    >
                      <TrashIcon />
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </Section>

      {choosing && (
        <AddTransformationConstraintDialog
          transformationId={id}
          columns={columns}
          onClose={() => setChoosing(false)}
          onReview={setAdding}
        />
      )}

      {adding && (
        <ConfirmChangeDialog
          title={`Add the constraint that ${addingWords}`}
          confirmLabel="Add constraint"
          whyIsKeptIn="the history of the transformation"
          preview={() => previewAddTransformationConstraint(id, adding)}
          apply={(_, why) => addTransformationConstraint(id, adding, why)}
          onClose={() => setAdding(null)}
          onDone={() => {
            setAdding(null)
            setChoosing(false)
            refresh()
          }}
        >
          <p>
            The constraint is added to the table of the transformation, which is refused when rows of the table break
            it. From then on a refresh whose rows would break it fails, and the table stays as it was. The definition
            stays as it is, so this makes no revision. It cannot be added while a refresh runs.
          </p>
          {adding.kind === 'ForeignKey' && (
            <p>
              The rows it refers to cannot be removed while rows here refer to them: a refresh of
              {adding.target.kind === 'Reference' ? ' the reference' : ` ${adding.target.id}`} that would leave one out
              fails until this transformation no longer refers to it.
              {adding.target.kind === 'Transformation' &&
                ` This transformation then depends on ${adding.target.id}, and is refreshed after it.`}
            </p>
          )}
        </ConfirmChangeDialog>
      )}

      {dropping && (
        <ConfirmChangeDialog
          title={`Drop the constraint that ${dropping.description}`}
          confirmLabel="Drop constraint"
          danger
          whyIsKeptIn="the history of the transformation"
          preview={() => previewDropTransformationConstraint(id, dropping)}
          apply={(_, why) => dropTransformationConstraint(id, dropping, why)}
          onClose={() => setDropping(null)}
          onDone={() => {
            setDropping(null)
            refresh()
          }}
        >
          <p>
            The constraint is dropped. The rows and the columns of the table stay as they are, and a refresh can then
            bring in rows it kept out.
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}
