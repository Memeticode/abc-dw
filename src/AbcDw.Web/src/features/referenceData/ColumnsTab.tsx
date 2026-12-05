import { useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import {
  changeColumns,
  dataKinds,
  previewColumnChange,
  queryKeys,
  type ColumnChange,
  type DataKind,
  type Reference,
} from '../../api/references'
import { KeyIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { ColumnSizeFields } from './ColumnSizeFields'
import { ConfirmChangeDialog } from './ConfirmChangeDialog'
import { describeKind, noSize, sizeToSend } from './values'

/** The columns of a reference, with the ways to add one and to drop one. */
export function ColumnsTab({ reference }: { reference: Reference }) {
  const queryClient = useQueryClient()
  const formId = useId()
  const [name, setName] = useState('')
  const [dataKind, setDataKind] = useState<DataKind>('String')
  const [size, setSize] = useState(noSize)

  // The change the user asked for and has yet to confirm.
  const [change, setChange] = useState<ColumnChange | null>(null)
  const added = change?.add[0]
  const dropped = change?.drop[0]

  const add = (event: FormEvent) => {
    event.preventDefault()
    if (name.trim() !== '') {
      setChange({
        add: [{ name: name.trim(), dataKind, isNullable: true, ...sizeToSend(dataKind, size) }],
        drop: [],
      })
    }
  }

  return (
    <div className="tab-content scroll">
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
                  <td className="mono">
                    {isKey && <KeyIcon />} {column.name}
                  </td>
                  <td>{describeKind(column)}</td>
                  <td>{column.isNullable ? 'Yes' : 'No'}</td>
                  <td>{isKey ? 'Yes' : 'No'}</td>
                  <td className="actions">
                    <button
                      type="button"
                      className="icon-button danger"
                      aria-label={`Drop the column ${column.name}`}
                      title={isKey ? 'A key column cannot be dropped' : 'Drop'}
                      disabled={isKey}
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
        <button type="submit" className="button" disabled={name.trim() === ''}>
          <PlusIcon />
          Add column
        </button>
      </form>

      {change && (
        <ConfirmChangeDialog
          title={added ? `Add the column ${added.name}` : `Drop the column ${dropped}`}
          confirmLabel={added ? 'Add column' : 'Drop column'}
          danger={!added}
          preview={() => previewColumnChange(reference.id, change)}
          apply={() => changeColumns(reference.id, change)}
          onClose={() => setChange(null)}
          onDone={() => {
            setChange(null)
            void queryClient.invalidateQueries({ queryKey: queryKeys.reference(reference.id) })
          }}
        >
          {added ? (
            <p>
              The column is added to the reference and to its history. It allows null, and every row
              there is now gets null in it.
            </p>
          ) : (
            <p>
              The column is dropped from the reference and from its history, together with every value
              it holds. It cannot be undone.
            </p>
          )}
        </ConfirmChangeDialog>
      )}
    </div>
  )
}
