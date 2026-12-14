import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import {
  addForeignKey,
  dropForeignKey,
  previewAddForeignKey,
  previewDropForeignKey,
  queryKeys,
  type NewForeignKey,
  type Reference,
  type ReferenceForeignKey,
} from '../../api/references'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { PlusIcon, TrashIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { AddForeignKeyDialog } from './AddForeignKeyDialog'

/** What a foreign key runs between, as it is said on the page: a foreign key has no other name here. */
const between = (columns: string[], reference: string) => `${columns.join(', ')} to ${reference}`

/**
 * The constraints on the rows of a reference, under their heading: its key, which it has from
 * the start and keeps, and its foreign keys, with the ways to add one and to drop one. A
 * foreign key is added in a form of its own, opened from beside the heading. It refers to the
 * key of another reference, and is told by which columns refer to which reference. The name
 * it has in the database is given to it by AbcDw and is not shown.
 */
export function ReferenceConstraints({ reference }: { reference: Reference }) {
  const queryClient = useQueryClient()

  // The form for a foreign key to add, which stays open under the confirmation, so that one
  // that cannot be added can be put right without picking its columns again.
  const [choosing, setChoosing] = useState(false)

  // What the user asked for and has yet to confirm.
  const [adding, setAdding] = useState<NewForeignKey | null>(null)
  const [dropping, setDropping] = useState<ReferenceForeignKey | null>(null)

  const refresh = () => void queryClient.invalidateQueries({ queryKey: queryKeys.reference(reference.id) })

  return (
    <>
      <Section
        title="Constraints"
        actions={
          <button type="button" className="button small" aria-label="Add a foreign key" onClick={() => setChoosing(true)}>
            <PlusIcon />
            Add
          </button>
        }
      >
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
      </Section>

      {choosing && <AddForeignKeyDialog reference={reference} onClose={() => setChoosing(false)} onReview={setAdding} />}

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
            setChoosing(false)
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
