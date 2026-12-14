import { useId, useState, type FormEvent } from 'react'
import type { DataKind } from '../../api/dataKinds'
import { maxColumnCommentLength, type Column, type ColumnAlteration, type NewColumn, type Reference } from '../../api/references'
import { Dialog } from '../../components/Dialog'
import { ColumnSizeFields } from './ColumnSizeFields'
import { commentToSend, describeAlteration, describeKind, kindsFrom, noSize, sizeOf, sizeToSend } from './values'

interface EditColumnDialogProps {
  reference: Reference
  column: Column
  onClose: () => void
  /** Called with the change the user asks for, which is then shown and confirmed. */
  onReview: (change: ColumnAlteration) => void
}

/**
 * The form for changing one column: its name, its kind of value, its size, whether it allows
 * null, and its comment. What the column is used for limits this, and the form says how. Nothing
 * is changed here: the change is handed on to be looked over first.
 */
export function EditColumnDialog({ reference, column, onClose, onReview }: EditColumnDialogProps) {
  const formId = useId()
  const isKey = reference.keyColumns.includes(column.name)
  const isChecked = reference.checks.some((check) => check.columns.includes(column.name))
  const [name, setName] = useState(column.name)
  const [dataKind, setDataKind] = useState<DataKind>(column.dataKind)
  const [size, setSize] = useState(() => sizeOf(column))
  const [isNullable, setIsNullable] = useState(column.isNullable)
  const [comment, setComment] = useState(column.comment ?? '')

  // A key column, an identity column, and a column that a check reads keep their kind. The
  // last also keeps its size, since the check is written for it.
  const otherKinds = isKey || column.isIdentity || isChecked ? [] : kindsFrom(column.dataKind)
  const hasSize = !column.isIdentity && !isChecked && (dataKind === 'String' || dataKind === 'Decimal')
  const limit = column.isIdentity
    ? 'This is an identity column, so only its name and its comment can be changed.'
    : isChecked && !isKey
      ? 'A check reads this column, so its kind and size stay as they are until the check is dropped.'
      : isKey
      ? column.dataKind === 'String'
        ? 'This column is part of the key, so it can only be renamed, given a larger max length, or given another comment.'
        : 'This column is part of the key, so only its name and its comment can be changed.'
      : null

  const to: NewColumn = {
    name: name.trim(),
    dataKind,
    isNullable,
    isIdentity: column.isIdentity,
    identitySeed: column.identitySeed,
    identityIncrement: column.identityIncrement,
    ...sizeToSend(dataKind, size),
    // Everything about the column is said again, so a comment that is left empty takes the one it has away.
    comment: commentToSend(comment),
  }
  const differs = describeAlteration(column, to).length > 0

  const chooseKind = (kind: DataKind) => {
    setDataKind(kind)
    // A size belongs to a kind: back at its own kind the column shows the size it has.
    setSize(kind === column.dataKind ? sizeOf(column) : noSize)
  }

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (differs && to.name !== '') {
      onReview({ column: column.name, to })
    }
  }

  return (
    <Dialog title={`Edit the column ${column.name}`} onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          {limit && <p className="note">{limit}</p>}

          <div className="field">
            <label htmlFor={`${formId}-name`}>Name</label>
            <input
              id={`${formId}-name`}
              type="text"
              className="mono"
              value={name}
              autoFocus
              autoComplete="off"
              spellCheck={false}
              onChange={(event) => setName(event.target.value)}
            />
          </div>

          <div className="field">
            <label htmlFor={`${formId}-kind`}>
              <span>Kind of value</span>
              <span className="field-kind">Now {describeKind(column)}</span>
            </label>
            <select
              id={`${formId}-kind`}
              value={dataKind}
              disabled={otherKinds.length === 0}
              aria-describedby={`${formId}-kind-hint`}
              onChange={(event) => chooseKind(event.target.value as DataKind)}
            >
              {[column.dataKind, ...otherKinds].map((kind) => (
                <option key={kind} value={kind}>
                  {kind}
                </option>
              ))}
            </select>
            <p className="field-hint" id={`${formId}-kind-hint`}>
              {otherKinds.length > 0
                ? 'A column can become a kind that every value it holds can be kept in exactly.'
                : limit === null
                  ? `A column of ${column.dataKind} values cannot become another kind.`
                  : 'The kind of this column stays as it is.'}
            </p>
          </div>

          {hasSize && (
            <div className="field">
              <span className="field-label">{dataKind === 'String' ? 'Max length' : 'Precision and scale'}</span>
              <ColumnSizeFields dataKind={dataKind} size={size} describes="of the column" onChange={setSize} />
            </div>
          )}

          <label className="check-field">
            <input
              type="checkbox"
              checked={!isKey && !column.isIdentity && isNullable}
              disabled={isKey || column.isIdentity}
              onChange={(event) => setIsNullable(event.target.checked)}
            />
            <span>Allows null</span>
            {(isKey || column.isIdentity) && <span className="field-kind">Never, for this column</span>}
          </label>

          <div className="field">
            <label htmlFor={`${formId}-comment`}>
              <span>Comment</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-comment`}
              rows={2}
              maxLength={maxColumnCommentLength}
              placeholder="What the column holds. It is kept in the database with the column."
              value={comment}
              onChange={(event) => setComment(event.target.value)}
            />
          </div>

          <p className="field-hint">
            Every value is kept as it is. A change is refused when a row holds a value that would not
            fit, or holds null in a column that is to stop allowing it. When only the history holds
            such a value, you are shown what would be lost before anything is changed.
          </p>
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={!differs || to.name === ''}>
            Review change
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
