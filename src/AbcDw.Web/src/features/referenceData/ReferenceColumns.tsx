import { useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { dataKinds, type DataKind } from '../../api/dataKinds'
import {
  changeColumns,
  maxColumnCommentLength,
  previewColumnChange,
  queryKeys,
  type Column,
  type ColumnChange,
  type Reference,
} from '../../api/references'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { KeyIcon, PencilIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { ColumnSizeFields } from './ColumnSizeFields'
import { EditColumnDialog } from './EditColumnDialog'
import { commentToSend, describeAlteration, describeKind, noSize, sizeToSend } from './values'

/** The columns of a reference, with the ways to add one, to change one, and to drop one. */
export function ReferenceColumns({ reference }: { reference: Reference }) {
  const queryClient = useQueryClient()
  const formId = useId()
  const [name, setName] = useState('')
  const [dataKind, setDataKind] = useState<DataKind>('String')
  const [size, setSize] = useState(noSize)
  const [comment, setComment] = useState('')

  // The column whose form is open. It stays open under the confirmation, so that a change
  // that cannot be made can be put right without typing it again.
  const [editing, setEditing] = useState<Column | null>(null)

  // The change the user asked for and has yet to confirm.
  const [change, setChange] = useState<ColumnChange | null>(null)
  const added = change?.add[0]
  const dropped = change?.drop[0]
  const altered = change?.change?.[0]

  // A column that an index is ordered by, or keeps, stays until that index is dropped.
  const indexed = new Set(
    reference.indexes.flatMap((index) => [...index.columns.map((column) => column.name), ...index.includedColumns]),
  )

  // So does a column that refers to another reference, until that foreign key is dropped.
  const referring = new Set(reference.foreignKeys.flatMap((foreignKey) => foreignKey.columns))

  const add = (event: FormEvent) => {
    event.preventDefault()
    if (name.trim() !== '') {
      setChange({
        add: [{ name: name.trim(), dataKind, isNullable: true, ...sizeToSend(dataKind, size), comment: commentToSend(comment) }],
        drop: [],
      })
    }
  }

  return (
    <>
      <div className="panel">
        <table className="grid plain">
          <thead>
            <tr>
              <th scope="col">
                <span className="th-label">Name</span>
              </th>
              <th scope="col">
                <span className="th-label">Kind of value</span>
              </th>
              <th scope="col">
                <span className="th-label">Allows null</span>
              </th>
              <th scope="col">
                <span className="th-label">Part of the key</span>
              </th>
              <th scope="col" className="actions">
                <span className="visually-hidden">Actions</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {reference.columns.map((column) => {
              const isKey = reference.keyColumns.includes(column.name)
              return (
                <tr key={column.name}>
                  <td>
                    <span className="mono">
                      {isKey && <KeyIcon />} {column.name}
                    </span>
                    {column.comment && <p className="column-comment">{column.comment}</p>}
                  </td>
                  <td>{describeKind(column)}</td>
                  <td>{column.isNullable ? 'Yes' : 'No'}</td>
                  <td>{isKey ? 'Yes' : 'No'}</td>
                  <td className="actions">
                    <button
                      type="button"
                      className="icon-button"
                      aria-label={`Edit the column ${column.name}`}
                      title="Edit"
                      onClick={() => setEditing(column)}
                    >
                      <PencilIcon />
                    </button>
                    <button
                      type="button"
                      className="icon-button danger"
                      aria-label={`Drop the column ${column.name}`}
                      title={
                        isKey
                          ? 'A key column cannot be dropped'
                          : referring.has(column.name)
                            ? 'A foreign key uses this column. Drop the foreign key first.'
                            : indexed.has(column.name)
                              ? 'An index uses this column. Drop the index first.'
                              : 'Drop'
                      }
                      disabled={isKey || indexed.has(column.name) || referring.has(column.name)}
                      onClick={() => setChange({ add: [], drop: [column.name] })}
                    >
                      <TrashIcon />
                    </button>
                  </td>
                </tr>
              )
            })}
          </tbody>
        </table>
      </div>

      <form className="panel add-column" onSubmit={add}>
        <h2>Add a column</h2>
        <div className="field">
          <label htmlFor={`${formId}-name`}>Name</label>
          <input
            id={`${formId}-name`}
            type="text"
            className="mono"
            value={name}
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
          <input
            id={`${formId}-comment`}
            type="text"
            placeholder="What it holds"
            value={comment}
            maxLength={maxColumnCommentLength}
            onChange={(event) => setComment(event.target.value)}
          />
        </div>
        <button type="submit" className="button" disabled={name.trim() === ''}>
          <PlusIcon />
          Add column
        </button>
      </form>

      {editing && (
        <EditColumnDialog
          reference={reference}
          column={editing}
          onClose={() => setEditing(null)}
          onReview={(alteration) => setChange({ add: [], drop: [], change: [alteration] })}
        />
      )}

      {change && (
        <ConfirmChangeDialog
          title={
            added
              ? `Add the column ${added.name}`
              : altered
                ? `Change the column ${altered.column}`
                : `Drop the column ${dropped}`
          }
          confirmLabel={added ? 'Add column' : altered ? 'Change column' : 'Drop column'}
          confirmWithWarningsLabel="Change column and lose this history"
          warningsTitle="Some history will be lost."
          warningsNote="The recorded changes stay. Only these values go, and they cannot be brought back."
          danger={!added && !altered}
          whyIsKeptIn="the history of the definition"
          preview={() => previewColumnChange(reference.id, change)}
          // History is only given up once the user has been shown what would be lost.
          apply={(plan, why) => changeColumns(reference.id, { ...change, loseHistory: plan.warnings.length > 0 }, why)}
          onClose={() => setChange(null)}
          onDone={() => {
            if (added) {
              setName('')
              setComment('')
            }
            setChange(null)
            setEditing(null)
            void queryClient.invalidateQueries({ queryKey: queryKeys.reference(reference.id) })
          }}
        >
          {added ? (
            <p>
              The column is added to the reference and to its history. It allows null, and every row
              there is now gets null in it.
            </p>
          ) : altered && editing ? (
            <>
              <ul className="changes">
                {describeAlteration(editing, altered.to).map((sentence) => (
                  <li key={sentence}>{sentence}</li>
                ))}
              </ul>
              <p>The same is done in the history of the reference. Every value in its rows is kept as it is.</p>
            </>
          ) : (
            <p>
              The column is dropped from the reference and from its history, together with every value
              it holds. It cannot be undone.
            </p>
          )}
        </ConfirmChangeDialog>
      )}
    </>
  )
}
