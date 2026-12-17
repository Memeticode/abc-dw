import { useState, type FormEvent, type ReactNode } from 'react'
import { PlusIcon, TrashIcon } from '../../components/icons'
import { maxIndexedLength, whyNotIndexed, type IndexableColumn } from '../referenceData/indexableColumn'

interface UniqueColumnsFormProps {
  /** The columns of the table, of which some are to be unique together. */
  columns: IndexableColumn[]
  /** What comes first in the form, such as the choice of what kind of constraint to add. */
  before?: ReactNode
  onClose: () => void
  /** Called with the columns the user asks for, which are then shown and confirmed. */
  onReview: (columns: string[]) => void
}

/**
 * The form for keeping columns of a table unique, as the body and footer of a dialog: the
 * columns no two rows may hold the same values in. Their order says nothing, so they are not
 * numbered. Nothing is changed here: the columns are handed on to be looked over first.
 */
export function UniqueColumnsForm({ columns, before, onClose, onReview }: UniqueColumnsFormProps) {
  // The columns picked so far. An empty name is a line that has yet to be filled in.
  const [names, setNames] = useState<string[]>([''])

  const picked = names.filter((name) => name !== '')
  const usable = columns.filter((column) => whyNotIndexed(column) === null)
  const complete = picked.length > 0 && picked.length === names.length

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (complete) {
      onReview(picked)
    }
  }

  return (
    <form className="dialog-form" onSubmit={submit} noValidate>
      <div className="dialog-body add-index">
        {before}

        <ul className="unique-columns" aria-label="The columns that are unique together">
          {names.map((name, position) => (
            <li key={position}>
              <select
                className="mono"
                aria-label={`Unique column ${position + 1}`}
                value={name}
                autoFocus={position === 0}
                onChange={(event) =>
                  setNames((current) => current.map((each, at) => (at === position ? event.target.value : each)))
                }
              >
                <option value="">Choose a column</option>
                {columns.map((each) => {
                  const reason = whyNotIndexed(each)
                  const elsewhere = names.some((other, at) => at !== position && other === each.name)
                  return (
                    <option key={each.name} value={each.name} disabled={reason !== null || elsewhere}>
                      {reason === null ? each.name : `${each.name} (${reason})`}
                    </option>
                  )
                })}
              </select>
              <button
                type="button"
                className="icon-button"
                aria-label={`Leave unique column ${position + 1} out`}
                title="Leave out"
                disabled={names.length === 1}
                onClick={() => setNames((current) => current.filter((_, at) => at !== position))}
              >
                <TrashIcon />
              </button>
            </li>
          ))}
        </ul>
        <button
          type="button"
          className="button small"
          disabled={names.length >= usable.length || names.some((name) => name === '')}
          onClick={() => setNames((current) => [...current, ''])}
        >
          <PlusIcon />
          Another column
        </button>

        <p className="field-hint">
          No two rows may hold the same values in these columns, taken together. Null counts as a value: two rows
          that hold nothing in them hold the same.
          {usable.length < columns.length && (
            <>
              {' '}
              A column of text needs a max length of at most {maxIndexedLength} to be kept unique, and a column of JSON
              or binary values cannot be.
            </>
          )}
        </p>
      </div>

      <footer className="dialog-footer">
        <button type="button" className="button" onClick={onClose}>
          Cancel
        </button>
        <button type="submit" className="button primary" disabled={!complete}>
          Review change
        </button>
      </footer>
    </form>
  )
}
