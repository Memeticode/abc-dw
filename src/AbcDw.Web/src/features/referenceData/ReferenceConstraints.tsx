import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import {
  addCheck,
  addForeignKey,
  dropCheck,
  dropForeignKey,
  previewAddCheck,
  previewAddForeignKey,
  previewDropCheck,
  previewDropForeignKey,
  queryKeys,
  type CheckCondition,
  type NewForeignKey,
  type Reference,
  type ReferenceCheck,
  type ReferenceForeignKey,
} from '../../api/references'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { PlusIcon, TrashIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { AddConstraintDialog } from './AddConstraintDialog'
import { describeCondition } from './checkText'

/** What a foreign key runs between, as it is said on the page: a foreign key has no other name here. */
const between = (columns: string[], reference: string) => `${columns.join(', ')} to ${reference}`

interface ConstraintsTableProps {
  /** The columns of the key, in key order. Empty while a reference that is being put together has none yet. */
  keyColumns: string[]
  foreignKeys: ReferenceForeignKey[]
  checks: ReferenceCheck[]
  /**
   * What taking one away is called on its button: `Drop` for one a reference has, and another
   * word for one that is only asked for so far.
   */
  dropWord: string
  /** Whether the reference a foreign key refers to is a link to its page. Not in a form the link would leave. */
  linked?: boolean
  onDropForeignKey: (foreignKey: ReferenceForeignKey) => void
  onDropCheck: (check: ReferenceCheck) => void
}

/**
 * The constraints of a reference as a table: its key, then its foreign keys, then its checks,
 * each with what it is about and what it asks, and a button that takes it away. The key has
 * none: a reference keeps its key.
 */
export function ConstraintsTable({
  keyColumns,
  foreignKeys,
  checks,
  dropWord,
  linked = true,
  onDropForeignKey,
  onDropCheck,
}: ConstraintsTableProps) {
  return (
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
              <span className="th-label">Rule</span>
            </th>
            <th scope="col" className="actions">
              <span className="visually-hidden">Actions</span>
            </th>
          </tr>
        </thead>
        <tbody>
          <tr>
            <td>Primary key</td>
            {keyColumns.length > 0 ? (
              <td className="mono wrap">{keyColumns.join(', ')}</td>
            ) : (
              <td className="muted">No column yet</td>
            )}
            <td className="muted">—</td>
            <td className="actions" />
          </tr>
          {foreignKeys.map((foreignKey) => (
            <tr key={foreignKey.name}>
              <td>Foreign key</td>
              <td className="mono wrap">{foreignKey.columns.join(', ')}</td>
              <td className="wrap">
                <span className="muted">refers to</span>{' '}
                {foreignKey.referencedReference === null ? (
                  <span className="mono">{foreignKey.referencedTable}</span>
                ) : linked ? (
                  <Link className="mono" to={`/reference-data/${encodeURIComponent(foreignKey.referencedReference)}`}>
                    {foreignKey.referencedReference}
                  </Link>
                ) : (
                  <span className="mono">{foreignKey.referencedReference}</span>
                )}{' '}
                <span className="mono">({foreignKey.referencedColumns.join(', ')})</span>
                {foreignKey.cascadesDeletes && (
                  <div className="muted">Removing a row there removes the rows here that refer to it.</div>
                )}
              </td>
              <td className="actions">
                <button
                  type="button"
                  className="icon-button danger for-change"
                  aria-label={`${dropWord} the foreign key from ${between(
                    foreignKey.columns,
                    foreignKey.referencedReference ?? foreignKey.referencedTable,
                  )}`}
                  title={dropWord}
                  onClick={() => onDropForeignKey(foreignKey)}
                >
                  <TrashIcon />
                </button>
              </td>
            </tr>
          ))}
          {checks.map((check) => (
            <tr key={check.name}>
              <td>Check</td>
              <td className="mono wrap">{check.columns.join(', ')}</td>
              <td className={check.condition ? 'wrap' : 'mono wrap'}>{check.description}</td>
              <td className="actions">
                <button
                  type="button"
                  className="icon-button danger for-change"
                  aria-label={`${dropWord} the check that ${check.description}`}
                  title={dropWord}
                  onClick={() => onDropCheck(check)}
                >
                  <TrashIcon />
                </button>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

/**
 * The constraints on the rows of a reference, under their heading: its key, which it has from
 * the start and keeps, its foreign keys, and its checks, with the ways to add one and to drop
 * one. A foreign key or a check is added in a form of its own, opened from beside the heading.
 * A foreign key refers to the key of another reference, and is told by which columns refer to
 * which reference. A check is told by what it asks. The name either has in the database is
 * given to it by AbcDw and is not shown.
 */
export function ReferenceConstraints({ reference }: { reference: Reference }) {
  const queryClient = useQueryClient()

  // The form for a constraint to add, which stays open under the confirmation, so that one
  // that cannot be added can be put right without picking its columns again.
  const [choosing, setChoosing] = useState(false)

  // What the user asked for and has yet to confirm.
  const [adding, setAdding] = useState<NewForeignKey | null>(null)
  const [dropping, setDropping] = useState<ReferenceForeignKey | null>(null)
  const [addingCheck, setAddingCheck] = useState<CheckCondition | null>(null)
  const [droppingCheck, setDroppingCheck] = useState<ReferenceCheck | null>(null)

  const refresh = () => void queryClient.invalidateQueries({ queryKey: queryKeys.reference(reference.id) })

  return (
    <>
      <Section
        title="Constraints"
        actions={
          <button type="button" className="button small for-change" aria-label="Add a constraint" onClick={() => setChoosing(true)}>
            <PlusIcon />
            Add
          </button>
        }
      >
        <ConstraintsTable
          keyColumns={reference.keyColumns}
          foreignKeys={reference.foreignKeys}
          checks={reference.checks}
          dropWord="Drop"
          onDropForeignKey={setDropping}
          onDropCheck={setDroppingCheck}
        />
      </Section>

      {choosing && (
        <AddConstraintDialog
          reference={reference}
          onClose={() => setChoosing(false)}
          onReviewForeignKey={setAdding}
          onReviewCheck={setAddingCheck}
        />
      )}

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

      {addingCheck && (
        <ConfirmChangeDialog
          title={`Add the check that ${describeCondition(addingCheck, reference.columns)}`}
          confirmLabel="Add check"
          whyIsKeptIn="the history of the definition"
          preview={() => previewAddCheck(reference.id, addingCheck)}
          apply={(_, why) => addCheck(reference.id, addingCheck, why)}
          onClose={() => setAddingCheck(null)}
          onDone={() => {
            setAddingCheck(null)
            setChoosing(false)
            refresh()
          }}
        >
          <p>
            From then on every row of <span className="mono">{reference.id}</span> meets it, or holds no value in{' '}
            {addingCheck.otherColumn ? 'a column' : 'the column'} it reads, and a row that would not is refused. It
            cannot be added while a row does not meet it.
          </p>
        </ConfirmChangeDialog>
      )}

      {droppingCheck && (
        <ConfirmChangeDialog
          title={`Drop the check that ${droppingCheck.description}`}
          confirmLabel="Drop check"
          danger
          whyIsKeptIn="the history of the definition"
          preview={() => previewDropCheck(reference.id, droppingCheck)}
          apply={(_, why) => dropCheck(reference.id, droppingCheck, why)}
          onClose={() => setDroppingCheck(null)}
          onDone={() => {
            setDroppingCheck(null)
            refresh()
          }}
        >
          <p>The check is dropped. The rows and the columns stay as they are, and rows can then hold what it kept out.</p>
        </ConfirmChangeDialog>
      )}
    </>
  )
}
