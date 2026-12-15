import { useQuery } from '@tanstack/react-query'
import { useId, useState, type FormEvent, type ReactNode } from 'react'
import { kindAndSize } from '../../api/dataKinds'
import { getReference, listReferences, queryKeys, type Column, type NewForeignKey, type Reference } from '../../api/references'
import { ErrorNote } from '../../components/Feedback'

const sizeOf = (column: Column) => kindAndSize(column.dataKind, column.maxLength, column.precision, column.scale)

/**
 * Why a column cannot refer to a column of another reference's key, in a few words, or null
 * when it can: the two hold the same kind of value in the same size. The server decides:
 * this only keeps a column that it would refuse from being picked.
 */
function whyNotReferring(column: Column, keyColumn: Column): string | null {
  if (sizeOf(column) !== sizeOf(keyColumn)) {
    return `${sizeOf(column)}, not ${sizeOf(keyColumn)}`
  }

  return column.dataKind === 'Binary' ? 'binary values have no max length' : null
}

interface AddForeignKeyFormProps {
  reference: Reference
  /** What comes first in the form, such as the choice of what kind of constraint to add. */
  before?: ReactNode
  onClose: () => void
  /** Called with the foreign key the user asks for, which is then shown and confirmed. */
  onReview: (foreignKey: NewForeignKey) => void
  /** What the button that hands the foreign key on says. Left out, it is to be looked over next. */
  submitLabel?: string
}

/**
 * The form for adding a foreign key to a reference, as the body and footer of a dialog: the
 * reference to refer to, and for each column of its key the column of this reference that is
 * to refer to it. Nothing is changed here: the foreign key is handed on to be looked over first.
 */
export function AddForeignKeyForm({
  reference,
  before,
  onClose,
  onReview,
  submitLabel = 'Review change',
}: AddForeignKeyFormProps) {
  const formId = useId()
  const [target, setTarget] = useState('')
  const [picked, setPicked] = useState<Record<string, string>>({})

  const references = useQuery({ queryKey: queryKeys.references, queryFn: listReferences })
  const others = (references.data ?? []).filter((each) => each.id !== reference.id)

  // The key of the reference that was chosen, which says how many columns are needed and of what kind.
  const referenced = useQuery({
    queryKey: queryKeys.definition(target),
    queryFn: () => getReference(target),
    enabled: target !== '',
  })
  const key = referenced.data
    ? referenced.data.keyColumns.flatMap((name) => referenced.data.columns.filter((column) => column.name === name))
    : []
  const complete = key.length > 0 && key.every((keyColumn) => (picked[keyColumn.name] ?? '') !== '')

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (complete) {
      onReview({
        columns: key.map((keyColumn) => picked[keyColumn.name]),
        referencedReference: target,
        referencedColumns: key.map((keyColumn) => keyColumn.name),
      })
    }
  }

  return (
    <form className="dialog-form" onSubmit={submit} noValidate>
      <div className="dialog-body add-foreign-key">
        {before}
        {references.isError ? (
          <ErrorNote error={references.error} onRetry={() => references.refetch()} />
        ) : (
          <div className="field">
            <label htmlFor={`${formId}-target`}>Reference to refer to</label>
            <select
              id={`${formId}-target`}
              className="mono"
              value={target}
              autoFocus
              disabled={others.length === 0}
              onChange={(event) => {
                setTarget(event.target.value)
                setPicked({})
              }}
            >
              <option value="">{others.length === 0 ? 'There is no other reference' : 'Choose a reference'}</option>
              {others.map((each) => (
                <option key={each.id} value={each.id}>
                  {each.id}
                </option>
              ))}
            </select>
          </div>
        )}

        {target !== '' && referenced.isError && (
          <ErrorNote error={referenced.error} onRetry={() => referenced.refetch()} />
        )}
        {key.length > 0 && (
          <ul className="key-pairs" aria-label={`The columns that refer to the key of ${target}`}>
            {key.map((keyColumn) => (
              <li key={keyColumn.name}>
                <select
                  className="mono"
                  aria-label={`The column that refers to ${keyColumn.name} of ${target}`}
                  value={picked[keyColumn.name] ?? ''}
                  onChange={(event) => setPicked((current) => ({ ...current, [keyColumn.name]: event.target.value }))}
                >
                  <option value="">Choose a column</option>
                  {reference.columns.map((each) => {
                    const reason = whyNotReferring(each, keyColumn)
                    const elsewhere = key.some((other) => other.name !== keyColumn.name && picked[other.name] === each.name)
                    return (
                      <option key={each.name} value={each.name} disabled={reason !== null || elsewhere}>
                        {reason === null ? each.name : `${each.name} (${reason})`}
                      </option>
                    )
                  })}
                </select>
                <span className="muted">refers to</span>
                <span className="mono">{keyColumn.name}</span>
                <span className="field-kind">{sizeOf(keyColumn)}</span>
              </li>
            ))}
          </ul>
        )}

        <p className="field-hint">
          A foreign key refers to the key of another reference. A row here must then match a row there, or hold no
          value, and a row there cannot be removed while rows here refer to it. A column refers to a key column of
          the same kind and size.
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
  )
}
