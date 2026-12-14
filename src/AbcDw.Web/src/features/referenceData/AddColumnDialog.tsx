import { useId, useState, type FormEvent } from 'react'
import { dataKinds, type DataKind } from '../../api/dataKinds'
import { maxColumnCommentLength, type NewColumn } from '../../api/references'
import { Dialog } from '../../components/Dialog'
import { ColumnSizeFields } from './ColumnSizeFields'
import { commentToSend, noSize, sizeToSend } from './values'

interface AddColumnDialogProps {
  onClose: () => void
  /** Called with the column the user asks for, which is then shown and confirmed. */
  onReview: (column: NewColumn) => void
}

/**
 * The form for adding a column to a reference: its name, its kind of value, its size, and its
 * comment. A column that is added allows null, since the rows there are have no value for it.
 * Nothing is changed here: the column is handed on to be looked over first.
 */
export function AddColumnDialog({ onClose, onReview }: AddColumnDialogProps) {
  const formId = useId()
  const [name, setName] = useState('')
  const [dataKind, setDataKind] = useState<DataKind>('String')
  const [size, setSize] = useState(noSize)
  const [comment, setComment] = useState('')

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (name.trim() !== '') {
      onReview({ name: name.trim(), dataKind, isNullable: true, ...sizeToSend(dataKind, size), comment: commentToSend(comment) })
    }
  }

  return (
    <Dialog title="Add a column" onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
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
            <label htmlFor={`${formId}-kind`}>Kind of value</label>
            <select id={`${formId}-kind`} value={dataKind} onChange={(event) => setDataKind(event.target.value as DataKind)}>
              {dataKinds.map((kind) => (
                <option key={kind} value={kind}>
                  {kind}
                </option>
              ))}
            </select>
          </div>

          {(dataKind === 'String' || dataKind === 'Decimal') && (
            <div className="field">
              <span className="field-label">{dataKind === 'String' ? 'Max length' : 'Precision and scale'}</span>
              <ColumnSizeFields dataKind={dataKind} size={size} describes="of the new column" onChange={setSize} />
            </div>
          )}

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
            The column allows null, and every row there is now gets null in it. Fill it, and then edit the column
            to stop allowing null.
          </p>
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={name.trim() === ''}>
            Review change
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
