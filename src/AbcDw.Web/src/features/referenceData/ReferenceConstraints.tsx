import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { Link } from 'react-router'
import { kindAndSize } from '../../api/dataKinds'
import {
  addForeignKey,
  dropForeignKey,
  getReference,
  listReferences,
  previewAddForeignKey,
  previewDropForeignKey,
  queryKeys,
  type Column,
  type NewForeignKey,
  type Reference,
  type ReferenceForeignKey,
} from '../../api/references'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { ErrorNote } from '../../components/Feedback'
import { PlusIcon, TrashIcon } from '../../components/icons'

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

/** What a foreign key runs between, as it is said on the page: a foreign key has no other name here. */
const between = (columns: string[], reference: string) => `${columns.join(', ')} to ${reference}`

/**
 * The constraints on the rows of a reference: its key, which it has from the start and
 * keeps, and its foreign keys, with the ways to add one and to drop one. A foreign key
 * refers to the key of another reference, and is told by which columns refer to which
 * reference. The name it has in the database is given to it by AbcDw and is not shown.
 */
export function ReferenceConstraints({ reference }: { reference: Reference }) {
  const queryClient = useQueryClient()
  const formId = useId()

  // The foreign key that is being put together: the reference to refer to, and for each
  // column of its key the column of this reference that is to refer to it.
  const [target, setTarget] = useState('')
  const [picked, setPicked] = useState<Record<string, string>>({})

  // What the user asked for and has yet to confirm.
  const [adding, setAdding] = useState<NewForeignKey | null>(null)
  const [dropping, setDropping] = useState<ReferenceForeignKey | null>(null)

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

  const add = (event: FormEvent) => {
    event.preventDefault()
    if (complete) {
      setAdding({
        columns: key.map((keyColumn) => picked[keyColumn.name]),
        referencedReference: target,
        referencedColumns: key.map((keyColumn) => keyColumn.name),
      })
    }
  }

  const refresh = () => void queryClient.invalidateQueries({ queryKey: queryKeys.reference(reference.id) })

  return (
    <>
      <div className="panel">
        <table className="grid plain definition">
          <thead>
            <tr>
              <th scope="col">
                <span className="th-label">Kind</span>
              </th>
              <th scope="col">
                <span className="th-label">Columns</span>
              </th>
              <th scope="col">
                <span className="th-label">Refers to</span>
              </th>
              <th scope="col" className="actions">
                <span className="visually-hidden">Actions</span>
              </th>
            </tr>
          </thead>
          <tbody>
            <tr>
              <td>Primary key</td>
              <td className="mono wrap">{reference.keyColumns.join(', ')}</td>
              <td className="muted">—</td>
              <td className="actions" />
            </tr>
            {reference.foreignKeys.map((foreignKey) => (
              <tr key={foreignKey.name}>
                <td>Foreign key</td>
                <td className="mono wrap">{foreignKey.columns.join(', ')}</td>
                <td className="wrap">
                  {foreignKey.referencedReference !== null ? (
                    <Link className="mono" to={`/reference-data/${encodeURIComponent(foreignKey.referencedReference)}`}>
                      {foreignKey.referencedReference}
                    </Link>
                  ) : (
                    <span className="mono">{foreignKey.referencedTable}</span>
                  )}{' '}
                  <span className="mono">({foreignKey.referencedColumns.join(', ')})</span>
                  {foreignKey.cascadesDeletes && (
                    <div className="muted">Removing a row there removes the rows here that refer to it.</div>
                  )}
                </td>
                <td className="actions">
                  <button
                    type="button"
                    className="icon-button danger"
                    aria-label={`Drop the foreign key from ${between(
                      foreignKey.columns,
                      foreignKey.referencedReference ?? foreignKey.referencedTable,
                    )}`}
                    title="Drop"
                    onClick={() => setDropping(foreignKey)}
                  >
                    <TrashIcon />
                  </button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      <form className="panel add-foreign-key" onSubmit={add}>
        <h2>Add a foreign key</h2>
        {references.isError ? (
          <ErrorNote error={references.error} onRetry={() => references.refetch()} />
        ) : (
          <div className="field">
            <label htmlFor={`${formId}-target`}>Reference to refer to</label>
            <select
              id={`${formId}-target`}
              className="mono"
              value={target}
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

        <button type="submit" className="button" disabled={!complete}>
          <PlusIcon />
          Add foreign key
        </button>
      </form>

      {adding && (
        <ConfirmChangeDialog
          title={`Add a foreign key from ${between(adding.columns, adding.referencedReference)}`}
          confirmLabel="Add foreign key"
          whyIsKeptIn="the history of the definition"
          preview={() => previewAddForeignKey(reference.id, adding)}
          apply={(_, why) => addForeignKey(reference.id, adding, why)}
          onClose={() => setAdding(null)}
          onDone={() => {
            setAdding(null)
            setTarget('')
            setPicked({})
            refresh()
          }}
        >
          <p>
            From then on a row of <span className="mono">{reference.id}</span> that holds{' '}
            {adding.columns.length === 1 ? 'a value in this column' : 'values in these columns'} must match a row of{' '}
            <span className="mono">{adding.referencedReference}</span>, and a row there cannot be removed, or given
            another key, while rows here refer to it. It cannot be added while a row here refers to a row that is
            not there.
          </p>
        </ConfirmChangeDialog>
      )}

      {dropping && (
        <ConfirmChangeDialog
          title={`Drop the foreign key from ${between(
            dropping.columns,
            dropping.referencedReference ?? dropping.referencedTable,
          )}`}
          confirmLabel="Drop foreign key"
          danger
          whyIsKeptIn="the history of the definition"
          preview={() => previewDropForeignKey(reference.id, dropping)}
          apply={(_, why) => dropForeignKey(reference.id, dropping, why)}
          onClose={() => setDropping(null)}
          onDone={() => {
            setDropping(null)
            refresh()
          }}
        >
          <p>
            The foreign key is dropped. The rows and the columns stay as they are, here and there. Rows here can
            then hold values that match no row of{' '}
            <span className="mono">{dropping.referencedReference ?? dropping.referencedTable}</span>.
          </p>
        </ConfirmChangeDialog>
      )}
    </>
  )
}
