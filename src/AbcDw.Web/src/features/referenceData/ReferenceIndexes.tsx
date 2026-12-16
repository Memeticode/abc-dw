import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import {
  addIndex,
  dropIndex,
  previewAddIndex,
  previewDropIndex,
  queryKeys,
  type IndexColumn,
  type NewIndex,
  type Reference,
  type ReferenceIndex,
} from '../../api/references'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { PlusIcon, TrashIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { AddIndexDialog } from './AddIndexDialog'

/** What an index is ordered by, as it is said on the page: an index has no other name here. */
const orderedBy = (columns: IndexColumn[]) =>
  columns.map((column) => (column.isDescending ? `${column.name} descending` : column.name)).join(', ')

interface IndexesTableProps {
  /** The indexes, of which there is at least one. */
  indexes: ReferenceIndex[]
  /**
   * What taking one away is called on its button: `Drop` for one a reference has, and another
   * word for one that is only asked for so far.
   */
  dropWord: string
  onDrop: (index: ReferenceIndex) => void
}

/**
 * The indexes of a reference as a table: what each is ordered by and whether it is unique,
 * with a button that takes it away.
 */
export function IndexesTable({ indexes, dropWord, onDrop }: IndexesTableProps) {
  return (
    <div className="panel">
      <table className="grid plain definition">
        <thead>
          <tr>
            <th scope="col">
              <span className="th-label">Ordered by</span>
            </th>
            <th scope="col">
              <span className="th-label">Unique</span>
            </th>
            <th scope="col" className="actions">
              <span className="visually-hidden">Actions</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {indexes.map((index) => (
            <tr key={index.name}>
              <td className="wrap">
                <span className="mono">{orderedBy(index.columns)}</span>
                {index.includedColumns.length > 0 && (
                  <div>
                    <span className="muted">also holds</span>{' '}
                    <span className="mono">{index.includedColumns.join(', ')}</span>
                  </div>
                )}
              </td>
              <td>{index.isUnique ? 'Yes' : 'No'}</td>
              <td className="actions">
                <button
                  type="button"
                  className="icon-button danger for-change"
                  aria-label={`${dropWord} the index on ${orderedBy(index.columns)}`}
                  title={dropWord}
                  onClick={() => onDrop(index)}
                >
                  <TrashIcon />
                </button>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

/**
 * The indexes of a reference's table beyond the one that keeps its key, under their heading,
 * with the ways to add one and to drop one. An index is added in a form of its own, opened
 * from beside the heading. An index is told by what it is ordered by. The name it has in the
 * database is given to it by AbcDw and is not shown.
 */
export function ReferenceIndexes({ reference }: { reference: Reference }) {
  const queryClient = useQueryClient()

  // The form for an index to add, which stays open under the confirmation, so that an index
  // that cannot be added can be put right without picking its columns again.
  const [choosing, setChoosing] = useState(false)

  // What the user asked for and has yet to confirm.
  const [adding, setAdding] = useState<NewIndex | null>(null)
  const [dropping, setDropping] = useState<ReferenceIndex | null>(null)

  const refresh = () => void queryClient.invalidateQueries({ queryKey: queryKeys.reference(reference.id) })

  return (
    <>
      <Section
        title="Indexes"
        actions={
          <button type="button" className="button small for-change" aria-label="Add an index" onClick={() => setChoosing(true)}>
            <PlusIcon />
            Add
          </button>
        }
      >
        {reference.indexes.length === 0 ? (
          <p className="muted">
            It has no index beyond the one that keeps its key,{' '}
            <span className="mono">{reference.keyColumns.join(', ')}</span>.
          </p>
        ) : (
          <IndexesTable indexes={reference.indexes} dropWord="Drop" onDrop={setDropping} />
        )}
      </Section>

      {choosing && <AddIndexDialog reference={reference} onClose={() => setChoosing(false)} onReview={setAdding} />}

      {adding && (
        <ConfirmChangeDialog
          title={`Add ${adding.isUnique ? 'a unique index' : 'an index'} on ${orderedBy(adding.columns)}`}
          confirmLabel="Add index"
          whyIsKeptIn="the history of the definition"
          preview={() => previewAddIndex(reference.id, adding)}
          apply={(_, why) => addIndex(reference.id, adding, why)}
          onClose={() => setAdding(null)}
          onDone={() => {
            setAdding(null)
            setChoosing(false)
            refresh()
          }}
        >
          {adding.isUnique ? (
            <p>
              The index is added to the table of the reference. From then on no two rows can hold the same values
              in {adding.columns.length === 1 ? 'this column' : 'these columns'}, and a row that would is refused.
              It cannot be added while two rows already do.
            </p>
          ) : (
            <p>
              The index is added to the table of the reference. Its rows and its columns stay as they are, and so
              does its history.
            </p>
          )}
        </ConfirmChangeDialog>
      )}

      {dropping && (
        <ConfirmChangeDialog
          title={`Drop the index on ${orderedBy(dropping.columns)}`}
          confirmLabel="Drop index"
          danger
          whyIsKeptIn="the history of the definition"
          preview={() => previewDropIndex(reference.id, dropping)}
          apply={(_, why) => dropIndex(reference.id, dropping, why)}
          onClose={() => setDropping(null)}
          onDone={() => {
            setDropping(null)
            refresh()
          }}
        >
          <p>
            The index is dropped. The rows and the columns of the reference stay as they are.
            {dropping.isUnique && ' Rows can then hold the same values in what it was ordered by.'}
          </p>
        </ConfirmChangeDialog>
      )}
    </>
  )
}
