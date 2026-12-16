import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import {
  changeColumns,
  previewColumnChange,
  queryKeys,
  type Column,
  type ColumnChange,
  type Reference,
} from '../../api/references'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { KeyIcon, PencilIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { AddColumnDialog } from './AddColumnDialog'
import { EditColumnDialog } from './EditColumnDialog'
import { describeAlteration, describeKind } from './values'

/**
 * The columns of a reference, under their heading, with the ways to add one, to change one,
 * and to drop one. A column is added in a form of its own, opened from beside the heading.
 */
export function ReferenceColumns({ reference }: { reference: Reference }) {
  const queryClient = useQueryClient()

  // The form that is open, for a column to add or for the column to change. It stays open
  // under the confirmation, so that a change that cannot be made can be put right without
  // typing it again.
  const [addingColumn, setAddingColumn] = useState(false)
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

  // And so does a column that a check reads, until that check is dropped.
  const checked = new Set(reference.checks.flatMap((check) => check.columns))

  return (
    <>
      <Section
        title="Columns"
        actions={
          <button type="button" className="button small for-change" aria-label="Add a column" onClick={() => setAddingColumn(true)}>
            <PlusIcon />
            Add
          </button>
        }
      >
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
                        className="icon-button for-change"
                        aria-label={`Edit the column ${column.name}`}
                        title="Edit"
                        onClick={() => setEditing(column)}
                      >
                        <PencilIcon />
                      </button>
                      <button
                        type="button"
                        className="icon-button danger for-change"
                        aria-label={`Drop the column ${column.name}`}
                        title={
                          isKey
                            ? 'A key column cannot be dropped'
                            : referring.has(column.name)
                              ? 'A foreign key uses this column. Drop the foreign key first.'
                              : indexed.has(column.name)
                                ? 'An index uses this column. Drop the index first.'
                                : checked.has(column.name)
                                  ? 'A check reads this column. Drop the check first.'
                                  : 'Drop'
                        }
                        disabled={
                          isKey || indexed.has(column.name) || referring.has(column.name) || checked.has(column.name)
                        }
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
      </Section>

      {addingColumn && (
        <AddColumnDialog
          onClose={() => setAddingColumn(false)}
          onReview={(column) => setChange({ add: [column], drop: [] })}
        />
      )}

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
            setChange(null)
            setAddingColumn(false)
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
