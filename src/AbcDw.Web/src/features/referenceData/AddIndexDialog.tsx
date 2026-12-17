import { useId, useState, type FormEvent } from 'react'
import type { Column, IndexColumn, NewIndex } from '../../api/references'
import { Dialog } from '../../components/Dialog'
import { PlusIcon, TrashIcon } from '../../components/icons'

/** The most characters a text column can hold and still be one an index is ordered by. */
const maxIndexedLength = 450

/**
 * Why an index cannot be ordered by a column, in a few words, or null when it can. The
 * server decides: this only keeps a column that it would refuse from being picked.
 */
function whyNotIndexed(column: IndexableColumn): string | null {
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

/** What the form needs to know of a column to tell whether an index can be ordered by it. */
type IndexableColumn = Pick<Column, 'name' | 'dataKind'> & { maxLength?: number | null }

const noColumn: IndexColumn = { name: '', isDescending: false }

interface AddIndexDialogProps {
  /**
   * What the index is for, of which the form reads the columns: a reference, which need not
   * exist yet, or the table of a transformation.
   */
  reference: { columns: IndexableColumn[] }
  /** Whether the form asks if the index is unique. Left out, it does. Without it the index is not unique. */
  offersUnique?: boolean
  onClose: () => void
  /** Called with the index the user asks for, which is then shown and confirmed. */
  onReview: (index: NewIndex) => void
  /** What the button that hands the index on says. Left out, the index is to be looked over next. */
  submitLabel?: string
}

/**
 * The form for adding an index to a reference's table: the columns it is ordered by, in
 * order, and whether it is unique. Nothing is changed here: the index is handed on, to be
 * looked over first, or to be kept with a reference that is still being put together.
 */
export function AddIndexDialog({
  reference,
  offersUnique = true,
  onClose,
  onReview,
  submitLabel = 'Review change',
}: AddIndexDialogProps) {
  const formId = useId()

  // The columns picked so far, in order, and whether the index is unique.
  const [columns, setColumns] = useState<IndexColumn[]>([noColumn])
  const [isUnique, setIsUnique] = useState(false)

  const picked = columns.filter((column) => column.name !== '')
  const usable = reference.columns.filter((column) => whyNotIndexed(column) === null)
  const unusable = reference.columns.filter((column) => whyNotIndexed(column) !== null)
  const complete = picked.length > 0 && picked.length === columns.length
  const setColumn = (position: number, change: Partial<IndexColumn>) =>
    setColumns((current) => current.map((column, at) => (at === position ? { ...column, ...change } : column)))

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (complete) {
      onReview({ columns: picked, isUnique })
    }
  }

  return (
    <Dialog title="Add an index" onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body add-index">
          <ol className="index-columns" aria-label="The columns the index is ordered by, the first counting most">
            {columns.map((column, position) => (
              <li key={position}>
                <select
                  className="mono"
                  aria-label={`Column ${position + 1} of the index`}
                  value={column.name}
                  autoFocus={position === 0}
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

          {offersUnique && (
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
          )}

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
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={!complete}>
            {submitLabel}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
