import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { addRow, changeRow, queryKeys, type Reference, type RowValues } from '../../api/references'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { KeyIcon } from '../../components/icons'
import { ValueField } from './ValueField'
import { describeKind, fromFieldText, keyOf, toFieldText } from './values'

interface RowDialogProps {
  reference: Reference
  /** The row to change, or null to add a new one. */
  row: RowValues | null
  onClose: () => void
}

/**
 * The form for one row: a field for each column, and a comment that is recorded with the
 * change. Changing a row sends only the columns that were changed.
 */
export function RowDialog({ reference, row, onClose }: RowDialogProps) {
  const queryClient = useQueryClient()
  const formId = useId()
  const [initial] = useState(() =>
    Object.fromEntries(reference.columns.map((column) => [column.name, toFieldText(row?.[column.name] ?? null)])),
  )
  const [fields, setFields] = useState(initial)
  const [comment, setComment] = useState('')
  const [showMissing, setShowMissing] = useState(false)

  // An identity column is filled in by the database, so it is shown but never sent.
  const writable = reference.columns.filter((column) => !column.isIdentity)
  const changed = writable.filter((column) => fields[column.name] !== initial[column.name])
  const toSend = row ? changed : writable
  const missing = toSend.filter((column) => !column.isNullable && fromFieldText(fields[column.name], column) === null)
  const keyChanged = row !== null && changed.some((column) => reference.keyColumns.includes(column.name))

  const save = useMutation({
    mutationFn: () => {
      const values = Object.fromEntries(
        toSend.map((column) => [column.name, fromFieldText(fields[column.name], column)]),
      )
      return row
        ? changeRow(reference.id, keyOf(reference, row), values, comment)
        : addRow(reference.id, values, comment)
    },
    onSuccess: async () => {
      // The rows, the history, and the list of changes of this reference are all out of date now.
      await queryClient.invalidateQueries({ queryKey: queryKeys.reference(reference.id) })
      onClose()
    },
  })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (missing.length > 0) {
      setShowMissing(true)
      return
    }

    save.mutate()
  }

  return (
    <Dialog title={row ? 'Edit row' : 'Add row'} placement="side" onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          {reference.columns.map((column, index) => {
            const fieldId = `${formId}-field-${index}`
            const isMissing = showMissing && missing.includes(column)
            return (
              <div className="field" key={column.name}>
                <label htmlFor={fieldId}>
                  {reference.keyColumns.includes(column.name) && <KeyIcon />}
                  <span className="mono">{column.name}</span>
                  <span className="field-kind">
                    {describeKind(column)}
                    {!column.isNullable && !column.isIdentity && ' · needs a value'}
                  </span>
                </label>
                {column.isIdentity ? (
                  <input
                    id={fieldId}
                    type="text"
                    value={fields[column.name]}
                    placeholder="Filled in by the database"
                    disabled
                  />
                ) : (
                  <ValueField
                    id={fieldId}
                    column={column}
                    text={fields[column.name]}
                    multiline={initial[column.name].includes('\n')}
                    invalid={isMissing}
                    onChange={(text) => setFields((current) => ({ ...current, [column.name]: text }))}
                  />
                )}
                {isMissing && <p className="field-error">This column needs a value.</p>}
              </div>
            )
          })}

          {keyChanged && (
            <p className="note">
              Changing the key is recorded as removing the row and adding it again under its new key.
            </p>
          )}

          <div className="field comment-field">
            <label htmlFor={`${formId}-comment`}>
              <span>Comment</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-comment`}
              rows={2}
              maxLength={2000}
              placeholder="Why this change is made. It is kept in the history."
              value={comment}
              onChange={(event) => setComment(event.target.value)}
            />
          </div>

          {save.isError && <ErrorNote error={save.error} />}
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button
            type="submit"
            className="button primary"
            disabled={save.isPending || (row !== null && changed.length === 0)}
          >
            {save.isPending ? 'Saving…' : row ? 'Save changes' : 'Add row'}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
