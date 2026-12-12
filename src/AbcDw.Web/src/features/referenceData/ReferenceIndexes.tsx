import { useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import {
  addIndex,
  dropIndex,
  previewAddIndex,
  previewDropIndex,
  queryKeys,
  type Column,
  type IndexColumn,
  type NewIndex,
  type Reference,
  type ReferenceIndex,
} from '../../api/references'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { PlusIcon, TrashIcon } from '../../components/icons'

/** The most characters a text column can hold and still be one an index is ordered by. */
const maxIndexedLength = 450

/**
 * Why an index cannot be ordered by a column, in a few words, or null when it can. The
 * server decides: this only keeps a column that it would refuse from being picked.
 */
function whyNotIndexed(column: Column): string | null {
  if (column.dataKind === 'JSON') {
    return 'JSON has no order'
  }

  if (column.dataKind === 'Binary') {
    return 'binary values have no max length'
  }

  if (column.dataKind === 'String' && column.maxLength == null) {
    return 'text of any length'
  }

  return column.dataKind === 'String' && column.maxLength != null && column.maxLength > maxIndexedLength
    ? `more than ${maxIndexedLength} characters`
    : null
}

/** What an index is ordered by, as it is said on the page: an index has no other name here. */
const orderedBy = (columns: IndexColumn[]) =>
  columns.map((column) => (column.isDescending ? `${column.name} descending` : column.name)).join(', ')

const noColumn: IndexColumn = { name: '', isDescending: false }

/**
 * The indexes of a reference's table beyond the one that keeps its key, with the ways to add
 * one and to drop one. An index is told by what it is ordered by. The name it has in the
 * database is given to it by AbcDw and is not shown.
 */
export function ReferenceIndexes({ reference }: { reference: Reference }) {
  const queryClient = useQueryClient()
  const formId = useId()

  // The index that is being put together: the columns picked so far, in order, and whether it is unique.
  const [columns, setColumns] = useState<IndexColumn[]>([noColumn])
  const [isUnique, setIsUnique] = useState(false)

  // What the user asked for and has yet to confirm.
  const [adding, setAdding] = useState<NewIndex | null>(null)
  const [dropping, setDropping] = useState<ReferenceIndex | null>(null)

  const picked = columns.filter((column) => column.name !== '')
  const usable = reference.columns.filter((column) => whyNotIndexed(column) === null)
  const unusable = reference.columns.filter((column) => whyNotIndexed(column) !== null)
  const setColumn = (position: number, change: Partial<IndexColumn>) =>
    setColumns((current) => current.map((column, at) => (at === position ? { ...column, ...change } : column)))

  const add = (event: FormEvent) => {
    event.preventDefault()
    if (picked.length > 0) {
      setAdding({ columns: picked, isUnique })
    }
  }

  const refresh = () => void queryClient.invalidateQueries({ queryKey: queryKeys.reference(reference.id) })

  return (
    <>
      {reference.indexes.length === 0 ? (
        <p className="muted">
          It has no index beyond the one that keeps its key, <span className="mono">{reference.keyColumns.join(', ')}</span>.
        </p>
      ) : (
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
              {reference.indexes.map((index) => (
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
                      className="icon-button danger"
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

      <form className="panel add-index" onSubmit={add}>
        <h2>Add an index</h2>
        <ol className="index-columns" aria-label="The columns the index is ordered by, the first counting most">
          {columns.map((column, position) => (
            <li key={position}>
              <select
                className="mono"
                aria-label={`Column ${position + 1} of the index`}
                value={column.name}
                onChange={(event) => setColumn(position, { name: event.target.value })}
              >
                <option value="">Choose a column</option>
                {reference.columns.map((each) => {
                  const reason = whyNotIndexed(each)
                  const elsewhere = columns.some((other, at) => at !== position && other.name === each.name)
                  return (
                    <option key={each.name} value={each.name} disabled={reason !== null || elsewhere}>
                      {reason === null ? each.name : `${each.name} (${reason})`}
                    </option>
                  )
                })}
              </select>
              <select
                aria-label={`Order of column ${position + 1}`}
                value={column.isDescending ? 'descending' : 'ascending'}
                onChange={(event) => setColumn(position, { isDescending: event.target.value === 'descending' })}
              >
                <option value="ascending">Ascending</option>
                <option value="descending">Descending</option>
              </select>
              <button
                type="button"
                className="icon-button"
                aria-label={`Leave column ${position + 1} out of the index`}
                title="Leave out"
                disabled={columns.length === 1}
                onClick={() => setColumns((current) => current.filter((_, at) => at !== position))}
              >
                <TrashIcon />
              </button>
            </li>
          ))}
        </ol>
        <button
          type="button"
          className="button small"
          disabled={columns.length >= usable.length || columns.some((column) => column.name === '')}
          onClick={() => setColumns((current) => [...current, noColumn])}
        >
          <PlusIcon />
          Another column
        </button>

        <label className="check-field" htmlFor={`${formId}-unique`}>
          <input
            id={`${formId}-unique`}
            type="checkbox"
            checked={isUnique}
            onChange={(event) => setIsUnique(event.target.checked)}
          />
          <span>Unique</span>
          <span className="field-kind">No two rows may hold the same values in these columns. Null counts as a value.</span>
        </label>

        <p className="field-hint">
          An index makes finding and sorting rows by its columns faster. The first column counts most.
          {unusable.length > 0 && (
            <>
              {' '}
              A column of text needs a max length of at most {maxIndexedLength} to be part of one, and a column of
              JSON or binary values cannot be.
            </>
          )}
        </p>

        <button type="submit" className="button" disabled={picked.length === 0 || picked.length < columns.length}>
          <PlusIcon />
          Add index
        </button>
      </form>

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
            setColumns([noColumn])
            setIsUnique(false)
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
