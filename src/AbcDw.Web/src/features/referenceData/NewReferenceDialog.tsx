import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Fragment, useEffect, useId, useRef, useState, type FormEvent } from 'react'
import { dataKinds, type DataKind } from '../../api/dataKinds'
import {
  createReference,
  maxColumnCommentLength,
  maxDescriptionLength,
  queryKeys,
  type CheckCondition,
  type Column,
  type NewForeignKey,
  type NewIndex,
  type Reference,
  type ReferenceCheck,
  type ReferenceForeignKey,
  type ReferenceIndex,
} from '../../api/references'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { PlusIcon, TrashIcon } from '../../components/icons'
import { AddConstraintDialog } from './AddConstraintDialog'
import { AddIndexDialog } from './AddIndexDialog'
import { describeCondition } from './checkText'
import { ColumnSizeFields } from './ColumnSizeFields'
import { IdentityFields } from './IdentityFields'
import { ConstraintsTable } from './ReferenceConstraints'
import { IndexesTable } from './ReferenceIndexes'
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

/** A column of the form as it is asked for. */
function toColumn(column: ColumnDraft): Column {
  const identity = identityToSend(column.isIdentity, column.identity)
  const size = sizeToSend(column.dataKind, column.size)
  return {
    name: column.name.trim(),
    dataKind: column.dataKind,
    // A key column and an identity column never allow null.
    isNullable: !column.isKey && !column.isIdentity && column.isNullable,
    isIdentity: column.isIdentity,
    identitySeed: identity.identitySeed ?? null,
    identityIncrement: identity.identityIncrement ?? null,
    maxLength: size.maxLength ?? null,
    precision: size.precision ?? null,
    scale: size.scale ?? null,
    comment: column.comment.trim() === '' ? null : column.comment.trim(),
  }
}

/**
 * A column that is asked for as the database is to hold it: a decimal column that says no
 * size has the one the server gives it, which is what a foreign key compares.
 */
const asHeld = (column: Column): Column =>
  column.dataKind === 'Decimal' ? { ...column, precision: column.precision ?? 38, scale: column.scale ?? 10 } : column

/**
 * What a constraint or an index of the form says of a column: which row of the form it is,
 * and not its name, so that it follows a column that is given another name afterwards.
 */
type ColumnRef = number

/** A foreign key as it was picked in the form. */
interface ForeignKeyDraft {
  draftId: number
  /** The columns that refer to the other reference's key columns, one for each and in the same order. */
  columns: ColumnRef[]
  referencedReference: string
  referencedColumns: string[]
}

/** A check as it was picked in the form: its condition, with the columns it reads. */
interface CheckDraft {
  draftId: number
  condition: CheckCondition
  column: ColumnRef
  otherColumn: ColumnRef | null
}

/** An index as it was picked in the form. */
interface IndexDraft {
  draftId: number
  columns: { column: ColumnRef; isDescending: boolean }[]
  isUnique: boolean
}

interface NewReferenceDialogProps {
  onClose: () => void
  /** Called with the new reference's ID once it has been created. */
  onCreated: (id: string) => void
}

/**
 * Asks for the ID, description, columns, and key of a new reference, and for the constraints
 * and indexes it is to have from the start, and creates it with them, or not at all.
 *
 * A foreign key, a check, or an index is picked in the form that adds one to a reference
 * that exists, opened on top of this one from beside its heading, and is listed here as it
 * is on the page of a reference. Whether each can be had is for the server to say when the
 * reference is created: the forms only keep what it would refuse from being picked.
 */
export function NewReferenceDialog({ onClose, onCreated }: NewReferenceDialogProps) {
  const queryClient = useQueryClient()
  const formId = useId()
  const [id, setId] = useState('')
  const [description, setDescription] = useState('')

  // The next number that tells a row of the form, or something picked in it, from the others.
  const [nextDraftId, setNextDraftId] = useState(1)
  const [columns, setColumns] = useState<ColumnDraft[]>([
    { ...emptyColumn, draftId: 0, isKey: true, isNullable: false },
  ])
  const [foreignKeys, setForeignKeys] = useState<ForeignKeyDraft[]>([])
  const [checks, setChecks] = useState<CheckDraft[]>([])
  const [indexes, setIndexes] = useState<IndexDraft[]>([])
  const [why, setWhy] = useState('')

  // The form that is open on top of this one, in which a constraint or an index is picked.
  const [adding, setAdding] = useState<'constraint' | 'index' | null>(null)

  // The button that opened it, which has the keyboard again once it has closed.
  const opener = useRef<HTMLButtonElement | null>(null)
  useEffect(() => {
    if (adding === null) {
      opener.current?.focus()
      opener.current = null
    }
  }, [adding])

  const nameOf = (column: ColumnRef) => columns.find((each) => each.draftId === column)?.name.trim() ?? ''

  // A column that was picked in a form is one of the rows that had a name then, so it is found.
  const refOf = (name: string): ColumnRef => columns.find((each) => each.name.trim() === name)?.draftId ?? -1

  // The reference as it stands in the form, for the forms that add to it: the columns that
  // have a name, each name once, as the database is to hold them.
  const named = columns.filter(
    (column, at) =>
      column.name.trim() !== '' && columns.findIndex((other) => other.name.trim() === column.name.trim()) === at,
  )
  const standing: Reference = {
    id: id.trim(),
    description: null,
    columns: named.map((column) => asHeld(toColumn(column))),
    keyColumns: named.filter((column) => column.isKey).map((column) => column.name.trim()),
    indexes: [],
    foreignKeys: [],
    checks: [],
  }

  // What was picked, by the names its columns have now.
  const askedForeignKeys: NewForeignKey[] = foreignKeys.map((foreignKey) => ({
    columns: foreignKey.columns.map(nameOf),
    referencedReference: foreignKey.referencedReference,
    referencedColumns: foreignKey.referencedColumns,
  }))
  const askedChecks: CheckCondition[] = checks.map((check) => ({
    ...check.condition,
    column: nameOf(check.column),
    otherColumn: check.otherColumn === null ? null : nameOf(check.otherColumn),
  }))
  const askedIndexes: NewIndex[] = indexes.map((index) => ({
    columns: index.columns.map((each) => ({ name: nameOf(each.column), isDescending: each.isDescending })),
    isUnique: index.isUnique,
  }))

  // The same, as a reference that exists has them, for the tables that list them. Each is told
  // by its number in the form where one of a reference is told by its name.
  const listedForeignKeys: ReferenceForeignKey[] = foreignKeys.map((foreignKey, at) => ({
    ...askedForeignKeys[at],
    name: String(foreignKey.draftId),
    referencedTable: `reference.${foreignKey.referencedReference}`,
    cascadesDeletes: false,
  }))
  const listedChecks: ReferenceCheck[] = checks.map((check, at) => ({
    name: String(check.draftId),
    columns: [nameOf(check.column), ...(check.otherColumn === null ? [] : [nameOf(check.otherColumn)])],
    definition: '',
    description: describeCondition(askedChecks[at], standing.columns),
    condition: askedChecks[at],
  }))
  const listedIndexes: ReferenceIndex[] = indexes.map((index, at) => ({
    ...askedIndexes[at],
    name: String(index.draftId),
    includedColumns: [],
  }))

  // The rows of the form that something picked reads, which stay until that has been taken away.
  const inUse = new Set<ColumnRef>([
    ...foreignKeys.flatMap((foreignKey) => foreignKey.columns),
    ...checks.flatMap((check) => (check.otherColumn === null ? [check.column] : [check.column, check.otherColumn])),
    ...indexes.flatMap((index) => index.columns.map((each) => each.column)),
  ])

  const create = useMutation({
    mutationFn: () =>
      createReference(
        {
          id: id.trim(),
          description: description.trim() === '' ? null : description.trim(),
          columns: columns.map(toColumn),
          keyColumns: columns.filter((column) => column.isKey).map((column) => column.name.trim()),
          foreignKeys: askedForeignKeys,
          checks: askedChecks.map((condition) => ({ condition })),
          indexes: askedIndexes,
        },
        why,
      ),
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

  const addForeignKey = (foreignKey: NewForeignKey) => {
    setForeignKeys((current) => [
      ...current,
      {
        draftId: nextDraftId,
        columns: foreignKey.columns.map(refOf),
        referencedReference: foreignKey.referencedReference,
        referencedColumns: foreignKey.referencedColumns,
      },
    ])
    setNextDraftId(nextDraftId + 1)
    setAdding(null)
  }

  const addCheck = (condition: CheckCondition) => {
    setChecks((current) => [
      ...current,
      {
        draftId: nextDraftId,
        condition,
        column: refOf(condition.column),
        otherColumn: condition.otherColumn ? refOf(condition.otherColumn) : null,
      },
    ])
    setNextDraftId(nextDraftId + 1)
    setAdding(null)
  }

  const addIndex = (index: NewIndex) => {
    setIndexes((current) => [
      ...current,
      {
        draftId: nextDraftId,
        columns: index.columns.map((each) => ({ column: refOf(each.name), isDescending: each.isDescending })),
        isUnique: index.isUnique,
      },
    ])
    setNextDraftId(nextDraftId + 1)
    setAdding(null)
  }

  // A constraint or an index is about columns, so there is none to pick until one has a name.
  const nothingToPick = standing.columns.length === 0 ? 'Name a column first.' : undefined

  const submit = (event: FormEvent) => {
    event.preventDefault()
    create.mutate()
  }

  return (
    <>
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
                            title={
                              inUse.has(column.draftId)
                                ? 'A constraint or an index below reads this column. Remove that first.'
                                : undefined
                            }
                            disabled={columns.length === 1 || inUse.has(column.draftId)}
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
            </fieldset>

            <section className="draft-part" aria-labelledby={`${formId}-constraints`}>
              <div className="draft-part-head">
                <h3 id={`${formId}-constraints`}>Constraints</h3>
                <button
                  type="button"
                  className="button small"
                  aria-label="Add a constraint"
                  title={nothingToPick}
                  disabled={nothingToPick !== undefined}
                  onClick={(event) => {
                    opener.current = event.currentTarget
                    setAdding('constraint')
                  }}
                >
                  <PlusIcon />
                  Add
                </button>
              </div>
              <ConstraintsTable
                keyColumns={columns
                  .filter((column) => column.isKey && column.name.trim() !== '')
                  .map((column) => column.name.trim())}
                foreignKeys={listedForeignKeys}
                checks={listedChecks}
                dropWord="Remove"
                linked={false}
                onDropForeignKey={(dropped) =>
                  setForeignKeys((current) => current.filter((each) => String(each.draftId) !== dropped.name))
                }
                onDropCheck={(dropped) =>
                  setChecks((current) => current.filter((each) => String(each.draftId) !== dropped.name))
                }
              />
            </section>

            <section className="draft-part" aria-labelledby={`${formId}-indexes`}>
              <div className="draft-part-head">
                <h3 id={`${formId}-indexes`}>Indexes</h3>
                <button
                  type="button"
                  className="button small"
                  aria-label="Add an index"
                  title={nothingToPick}
                  disabled={nothingToPick !== undefined}
                  onClick={(event) => {
                    opener.current = event.currentTarget
                    setAdding('index')
                  }}
                >
                  <PlusIcon />
                  Add
                </button>
              </div>
              {listedIndexes.length === 0 ? (
                <p className="muted">None beyond the one that keeps its key.</p>
              ) : (
                <IndexesTable
                  indexes={listedIndexes}
                  dropWord="Remove"
                  onDrop={(dropped) =>
                    setIndexes((current) => current.filter((each) => String(each.draftId) !== dropped.name))
                  }
                />
              )}
            </section>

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

      {adding === 'constraint' && (
        <AddConstraintDialog
          reference={standing}
          submitLabel="Add constraint"
          onClose={() => setAdding(null)}
          onReviewForeignKey={addForeignKey}
          onReviewCheck={addCheck}
        />
      )}

      {adding === 'index' && (
        <AddIndexDialog
          reference={standing}
          submitLabel="Add index"
          onClose={() => setAdding(null)}
          onReview={addIndex}
        />
      )}
    </>
  )
}
