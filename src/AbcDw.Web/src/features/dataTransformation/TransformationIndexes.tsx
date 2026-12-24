import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import type { IndexColumn } from '../../api/references'
import {
  addTransformationIndex,
  dropTransformationIndex,
  previewAddTransformationIndex,
  previewDropTransformationIndex,
  transformationKeys,
  type Transformation,
  type TransformationIndex,
} from '../../api/transformations'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { PlusIcon, TrashIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { AddIndexDialog } from '../referenceData/AddIndexDialog'
import { orderedBy } from './indexText'

/**
 * The indexes of a transformation's table, under their heading, with the ways to add one and
 * to drop one. An index is told by what it is ordered by. The name it has in the database is
 * made up by AbcDw and is not shown. Adding and dropping are kept in the history of the
 * transformation, and make no revision: an index is no part of what produces the rows.
 */
export function TransformationIndexes({ transformation }: { transformation: Transformation }) {
  const queryClient = useQueryClient()
  const { id } = transformation

  // The form for an index to add, which stays open under the confirmation, so that an index
  // that cannot be added can be put right without picking its columns again.
  const [choosing, setChoosing] = useState(false)

  // What the user asked for and has yet to confirm.
  const [adding, setAdding] = useState<IndexColumn[] | null>(null)
  const [dropping, setDropping] = useState<TransformationIndex | null>(null)

  const refresh = () => void queryClient.invalidateQueries({ queryKey: transformationKeys.all })

  // An index can be ordered by any column of the table, its identity key among them.
  const columns = [
    ...(transformation.identityColumn === null
      ? []
      : [{ name: transformation.identityColumn, dataKind: 'Int64' as const, maxLength: null }]),
    ...transformation.columns,
  ]

  return (
    <div className="transformation-indexes">
      {/* The dialogs stand outside the part that folds, so that Add opens one while the part is folded. */}
      <Section
        title="Indexes"
        actions={
          <button type="button" className="button small for-change" aria-label="Add an index" onClick={() => setChoosing(true)}>
            <PlusIcon />
            Add
          </button>
        }
      >
        {transformation.indexes.length === 0 ? (
          <p className="muted">
            Its table has no index beyond the {transformation.identityColumn === null ? 'one that keeps' : 'ones that keep'} its
            key{transformation.identityColumn !== null && ' and its merge key'}.
          </p>
        ) : (
          <div className="panel">
            <table className="grid plain definition">
              <thead>
                <tr>
                  <th scope="col">
                    <span className="th-label">Ordered by</span>
                  </th>
                  <th scope="col" className="actions">
                    <span className="visually-hidden">Actions</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {transformation.indexes.map((index) => (
                  <tr key={index.name}>
                    <td className="wrap mono">{orderedBy(index.columns)}</td>
                    <td className="actions">
                      <button
                        type="button"
                        className="icon-button danger for-change"
                        aria-label={`Drop the index on ${orderedBy(index.columns)}`}
                        title="Drop"
                        onClick={() => setDropping(index)}
                      >
                        <TrashIcon />
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Section>

      {choosing && (
        <AddIndexDialog
          reference={{ columns }}
          offersUnique={false}
          onClose={() => setChoosing(false)}
          onReview={(index) => setAdding(index.columns)}
        />
      )}

      {adding && (
        <ConfirmChangeDialog
          title={`Add an index on ${orderedBy(adding)}`}
          confirmLabel="Add index"
          whyIsKeptIn="the history of the transformation"
          preview={() => previewAddTransformationIndex(id, adding)}
          apply={(_, why) => addTransformationIndex(id, adding, why)}
          onClose={() => setAdding(null)}
          onDone={() => {
            setAdding(null)
            setChoosing(false)
            refresh()
          }}
        >
          <p>
            The index is added to the table of the transformation. Its rows and its definition stay as they are, so
            this makes no revision. It cannot be added while a refresh runs.
          </p>
        </ConfirmChangeDialog>
      )}

      {dropping && (
        <ConfirmChangeDialog
          title={`Drop the index on ${orderedBy(dropping.columns)}`}
          confirmLabel="Drop index"
          danger
          whyIsKeptIn="the history of the transformation"
          preview={() => previewDropTransformationIndex(id, dropping)}
          apply={(_, why) => dropTransformationIndex(id, dropping, why)}
          onClose={() => setDropping(null)}
          onDone={() => {
            setDropping(null)
            refresh()
          }}
        >
          <p>The index is dropped. The rows and the columns of the table stay as they are.</p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}
