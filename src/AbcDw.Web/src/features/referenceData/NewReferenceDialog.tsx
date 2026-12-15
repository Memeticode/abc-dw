import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Fragment, useId, useState, type FormEvent } from 'react'
import { dataKinds, type DataKind } from '../../api/dataKinds'
import { createReference, maxColumnCommentLength, maxDescriptionLength, queryKeys } from '../../api/references'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { PlusIcon, TrashIcon } from '../../components/icons'
import { ColumnSizeFields } from './ColumnSizeFields'
import { IdentityFields } from './IdentityFields'
import {
  canBeIdentity,
  identityToSend,
  noIdentity,
  noSize,
  sizeToSend,
  type IdentityDraft,
  type SizeDraft,
} from './values'

/** A column as it is typed into the form. */
interface ColumnDraft {
  /** Tells the rows of the form apart while their names are still being typed. */
  draftId: number
  name: string
  dataKind: DataKind
  size: SizeDraft
  isKey: boolean
  isNullable: boolean
  isIdentity: boolean
  identity: IdentityDraft
  /** What the column holds, kept in the database with it. Empty for none. */
  comment: string
}

/** A column that has had nothing typed for it yet. */
const emptyColumn = {
  name: '',
  dataKind: 'String',
  size: noSize,
  isIdentity: false,
  identity: noIdentity,
  comment: '',
} as const

interface NewReferenceDialogProps {
  onClose: () => void
  /** Called with the new reference's ID once it has been created. */
  onCreated: (id: string) => void
}

/** Asks for the ID, description, columns, and key of a new reference, and creates it. */
export function NewReferenceDialog({ onClose, onCreated }: NewReferenceDialogProps) {
  const queryClient = useQueryClient()
  const formId = useId()
  const [id, setId] = useState('')
  const [description, setDescription] = useState('')
  const [nextDraftId, setNextDraftId] = useState(1)
  const [columns, setColumns] = useState<ColumnDraft[]>([
    { ...emptyColumn, draftId: 0, isKey: true, isNullable: false },
  ])
  const [why, setWhy] = useState('')

  const create = useMutation({
    mutationFn: () =>
      createReference({
        id: id.trim(),
        description: description.trim() === '' ? null : description.trim(),
        columns: columns.map((column) => ({
          name: column.name.trim(),
          dataKind: column.dataKind,
          // A key column and an identity column never allow null.
          isNullable: !column.isKey && !column.isIdentity && column.isNullable,
          ...identityToSend(column.isIdentity, column.identity),
          ...sizeToSend(column.dataKind, column.size),
          comment: column.comment.trim() === '' ? null : column.comment.trim(),
        })),
        keyColumns: columns.filter((column) => column.isKey).map((column) => column.name.trim()),
      }, why),
    onSuccess: async (reference) => {
      await queryClient.invalidateQueries({ queryKey: queryKeys.references, exact: true })
      onCreated(reference.id)
    },
  })

  const update = (draftId: number, change: Partial<ColumnDraft>) =>
    setColumns((current) => current.map((column) => (column.draftId === draftId ? { ...column, ...change } : column)))

  const addColumn = () => {
    setColumns((current) => [...current, { ...emptyColumn, draftId: nextDraftId, isKey: false, isNullable: true }])
    setNextDraftId(nextDraftId + 1)
  }

  const submit = (event: FormEvent) => {
    event.preventDefault()
    create.mutate()
  }

  return (
    <Dialog title="New reference" onClose={onClose} wide>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <div className="field">
            <label htmlFor={`${formId}-id`}>ID</label>
            <input
              id={`${formId}-id`}
              type="text"
              className="mono"
              value={id}
              autoFocus
              autoComplete="off"
              spellCheck={false}
              aria-describedby={`${formId}-id-hint`}
              onChange={(event) => setId(event.target.value)}
            />
            <p className="field-hint" id={`${formId}-id-hint`}>
              Lower-case letters, digits, and single underscores, up to 40 characters. The ID names the
              table, so it cannot be changed later.
            </p>
          </div>

          <div className="field">
            <label htmlFor={`${formId}-description`}>
              <span>Description</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-description`}
              rows={2}
              maxLength={maxDescriptionLength}
              placeholder="What the reference holds and what it is for."
              aria-describedby={`${formId}-description-hint`}
              value={description}
              onChange={(event) => setDescription(event.target.value)}
            />
            <p className="field-hint" id={`${formId}-description-hint`}>
              It is kept in the database as the comment of the reference's table, and can be changed later.
            </p>
          </div>

          <fieldset className="column-drafts">
            <legend>Columns</legend>
            <table>
              <thead>
                <tr>
                  <th scope="col">Name</th>
                  <th scope="col">Kind of value</th>
                  <th scope="col">Size</th>
                  <th scope="col">Key</th>
                  <th scope="col">Allows null</th>
                  <th scope="col">Identity</th>
                  <th scope="col">
                    <span className="visually-hidden">Remove</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {columns.map((column, index) => (
                  <Fragment key={column.draftId}>
                    <tr>
                      <td>
                        <input
                          type="text"
                          className="mono"
                          aria-label={`Name of column ${index + 1}`}
                          value={column.name}
                          autoComplete="off"
                          spellCheck={false}
                          onChange={(event) => update(column.draftId, { name: event.target.value })}
                        />
                      </td>
                      <td>
                        <select
                          aria-label={`Kind of value of column ${index + 1}`}
                          value={column.dataKind}
                          onChange={(event) => {
                            const dataKind = event.target.value as DataKind
                            // Only a column of whole numbers can be an identity column.
                            update(column.draftId, {
                              dataKind,
                              isIdentity: column.isIdentity && canBeIdentity(dataKind),
                            })
                          }}
                        >
                          {dataKinds.map((kind) => (
                            <option key={kind} value={kind}>
                              {kind}
                            </option>
                          ))}
                        </select>
                      </td>
                      <td>
                        <ColumnSizeFields
                          dataKind={column.dataKind}
                          size={column.size}
                          describes={`of column ${index + 1}`}
                          onChange={(size) => update(column.draftId, { size })}
                        />
                      </td>
                      <td className="check">
                        <input
                          type="checkbox"
                          aria-label={`Column ${index + 1} is part of the key`}
                          checked={column.isKey}
                          onChange={(event) => update(column.draftId, { isKey: event.target.checked })}
                        />
                      </td>
                      <td className="check">
                        <input
                          type="checkbox"
                          aria-label={`Column ${index + 1} allows null`}
                          checked={!column.isKey && !column.isIdentity && column.isNullable}
                          disabled={column.isKey || column.isIdentity}
                          onChange={(event) => update(column.draftId, { isNullable: event.target.checked })}
                        />
                      </td>
                      <td>
                        <div className="identity-cell">
                          <input
                            type="checkbox"
                            aria-label={`Column ${index + 1} is an identity column`}
                            title={
                              canBeIdentity(column.dataKind)
                                ? 'The database fills the column in with a number of its own for each new row.'
                                : 'Only a column of whole numbers can be an identity column.'
                            }
                            checked={column.isIdentity}
                            disabled={!canBeIdentity(column.dataKind)}
                            onChange={(event) => update(column.draftId, { isIdentity: event.target.checked })}
                          />
                          {column.isIdentity && (
                            <IdentityFields
                              identity={column.identity}
                              describes={`of column ${index + 1}`}
                              onChange={(identity) => update(column.draftId, { identity })}
                            />
                          )}
                        </div>
                      </td>
                      <td>
                        <button
                          type="button"
                          className="icon-button"
                          aria-label={`Remove column ${index + 1}`}
                          disabled={columns.length === 1}
                          onClick={() => setColumns(columns.filter((other) => other.draftId !== column.draftId))}
                        >
                          <TrashIcon />
                        </button>
                      </td>
                    </tr>
                    <tr className="comment-row">
                      <td colSpan={6}>
                        <input
                          type="text"
                          aria-label={`Comment on column ${index + 1}`}
                          placeholder="Comment: what the column holds (optional)"
                          value={column.comment}
                          maxLength={maxColumnCommentLength}
                          onChange={(event) => update(column.draftId, { comment: event.target.value })}
                        />
                      </td>
                    </tr>
                  </Fragment>
                ))}
              </tbody>
            </table>
            <button type="button" className="button small" onClick={addColumn}>
              <PlusIcon />
              Add column
            </button>
            <p className="field-hint">
              The key columns together tell one row from another. A reference needs at least one, and the
              history of each row is kept by its key. An identity column is filled in by the database with
              a number of its own for each new row, which makes it a ready-made key: the first row gets
              the number it counts from, and each row after it a number that much further on, from 1 by 1
              unless you say otherwise. A size is a max length for text, or the number of digits in all and
              after the decimal point for a decimal. A comment says what a column holds; it is kept in the
              database with the column, where other tools can read it too.
            </p>
          </fieldset>

          <div className="field comment-field">
            <label htmlFor={`${formId}-why`}>
              <span>Why</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-why`}
              rows={2}
              maxLength={2000}
              placeholder="Why the reference is made. It is kept in the history of its definition."
              value={why}
              onChange={(event) => setWhy(event.target.value)}
            />
          </div>

          {create.isError && <ErrorNote error={create.error} />}
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={create.isPending}>
            {create.isPending ? 'Creating…' : 'Create reference'}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
