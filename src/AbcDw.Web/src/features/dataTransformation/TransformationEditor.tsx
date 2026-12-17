import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { lazy, Suspense, useId, useMemo, useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router'
import { administrationKeys, getDatabase } from '../../api/administration'
import { ApiError } from '../../api/client'
import { relationText } from '../../api/dataSources'
import { maxDescriptionLength } from '../../api/references'
import {
  changeTransformation,
  getReadable,
  getTransformation,
  inspectSql,
  previewSqlRows,
  previewChangeTransformation,
  previewRegisterTransformation,
  registerTransformation,
  transformationKeys,
  type Transformation,
  type TransformationColumn,
  type TransformationDraft,
  type TransformationRead,
  type TransformationReadable,
} from '../../api/transformations'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import type { SqlEditorTable } from '../../components/SqlEditor'
import { ChevronLeftIcon } from '../../components/icons'
import { ColumnSizeFields } from '../referenceData/ColumnSizeFields'
import { ValueCell } from '../referenceData/ValueField'
import { sizeToSend, type SizeDraft } from '../referenceData/values'

// The SQL box is fetched when a form that has one opens, so the pages without one do not carry it.
const SqlEditor = lazy(() => import('../../components/SqlEditor').then((module) => ({ default: module.SqlEditor })))

/** A column as it is being decided on: what the database said of it, and what the engineer says. */
interface ColumnDraft {
  name: string
  dataKind: TransformationColumn['dataKind']
  size: SizeDraft
  required: boolean
  isMergeKey: boolean
  /** True for a column the transformation already has, which cannot be changed. */
  fixed: boolean
}

const draftOf = (column: TransformationColumn, isMergeKey: boolean, fixed: boolean): ColumnDraft => ({
  name: column.name,
  dataKind: column.dataKind,
  size: {
    maxLength: column.maxLength?.toString() ?? '',
    precision: column.precision?.toString() ?? '',
    scale: column.scale?.toString() ?? '',
  },
  required: !column.isNullable,
  isMergeKey,
  fixed,
})

/** How many rows of the SQL are shown when it has been previewed. */
const previewRows = 25

/** The size of a column that cannot be changed, as text. */
function sizeText(column: ColumnDraft): string {
  if (column.dataKind === 'String') return column.size.maxLength === '' ? 'Any length' : column.size.maxLength
  if (column.dataKind === 'Decimal' && column.size.precision !== '') return `${column.size.precision}, ${column.size.scale}`
  return '–'
}

/** What something an input may read is, in the few words shown beside its name while SQL is written. */
function readableText(readable: TransformationReadable) {
  if (readable.kind === 'SourceDataset') return `dataset of ${readable.sourceId}`
  if (readable.kind === 'Transformation') return 'transformation'
  return readable.relation.name === readable.id ? 'reference' : `changes of reference ${readable.id}`
}

/** The form for a transformation that is yet to be registered. */
export function NewTransformation() {
  return <Editor existing={null} />
}

/** The form for changing the transformation the address names. */
export function ChangeTransformation() {
  const { id = '' } = useParams()
  const transformation = useQuery({ queryKey: transformationKeys.one(id), queryFn: () => getTransformation(id) })

  if (transformation.isPending) {
    return <Loading label="Loading the transformation…" />
  }

  if (transformation.isError) {
    return (
      <div className="pad">
        <ErrorNote error={transformation.error} onRetry={() => transformation.refetch()} />
      </div>
    )
  }

  return <Editor key={`${id}/${transformation.data.revision}`} existing={transformation.data} />
}

/**
 * Defines a transformation, or changes one. The database looks at the SQL first and says
 * what it returns and reads. The engineer then says how long text can be, how many digits a
 * number has, which columns must have a value, and which tell one row from another. Nothing
 * is registered until the steps have been shown and confirmed.
 */
function Editor({ existing }: { existing: Transformation | null }) {
  const formId = useId()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [id, setId] = useState(existing?.id ?? '')
  const [name, setName] = useState(existing?.name ?? '')
  const [description, setDescription] = useState(existing?.description ?? '')
  const [sql, setSql] = useState(existing?.sql ?? '')
  // The engine decides which keywords and functions the SQL box offers. Until it is known, standard SQL is offered.
  const database = useQuery({ queryKey: administrationKeys.database, queryFn: getDatabase, staleTime: Infinity })
  // The names the SQL box offers: everything an input may read. Without them the box still works.
  const readable = useQuery({ queryKey: transformationKeys.readable, queryFn: getReadable })
  const tables = useMemo<SqlEditorTable[]>(
    () =>
      (readable.data ?? [])
        // A transformation cannot read its own table.
        .filter((each) => !(each.kind === 'Transformation' && each.id === existing?.id))
        .map((each) => ({
          schema: each.relation.schema,
          name: each.relation.name,
          detail: readableText(each),
          columns: each.columns.map((column) => ({ name: column.name, detail: column.dataKind })),
        })),
    [readable.data, existing?.id],
  )

  // The SQL that was last previewed, which the columns below belong to. Other SQL has to be previewed before it can be registered.
  const [lookedAt, setLookedAt] = useState<string | null>(existing?.sql ?? null)
  const [columns, setColumns] = useState<ColumnDraft[]>(
    existing?.columns.map((column) => draftOf(column, existing.mergeKeyColumns.includes(column.name), true)) ?? [],
  )
  const [reads, setReads] = useState<TransformationRead[]>(existing?.reads ?? [])
  const [confirming, setConfirming] = useState(false)

  // The identity key: whether the table is to have one, and what it is called. A name that
  // was not typed follows the ID. A key the transformation has stays, under its name.
  const keyIsFixed = existing !== null && existing.identityColumn !== null
  const [hasIdentityKey, setHasIdentityKey] = useState(keyIsFixed)
  const [typedIdentityName, setTypedIdentityName] = useState<string | null>(existing?.identityColumn ?? null)
  const identityName = (typedIdentityName ?? (id.trim() === '' ? '' : `${id.trim()}_id`)).trim()

  const look = useMutation({
    mutationFn: (asked: string) => inspectSql(asked),
    onSuccess: (inspection, asked) => {
      // What was said of a column before is kept when the SQL still returns it.
      setColumns((before) =>
        inspection.columns.map(
          (column) =>
            before.find((each) => each.name === column.name && each.dataKind === column.dataKind) ??
            draftOf(column, false, false),
        ),
      )
      setReads(inspection.reads)
      setLookedAt(asked)
      rows.mutate(asked)
    },
  })

  // Where the database could not read the SQL, for as long as the SQL is the one it was asked about.
  const place = look.error instanceof ApiError && look.variables === sql ? look.error.place : null
  const faultMessage = look.error?.message ?? ''
  const fault = useMemo(
    () => (place === null ? null : { from: place.position, to: place.position + place.length, message: faultMessage }),
    [place, faultMessage],
  )

  // The first rows the SQL returns, which the database runs it for. They are asked for once
  // the SQL has passed, and what goes wrong with them does not stand in the way of the columns.
  const rows = useMutation({ mutationFn: (looked: string) => previewSqlRows(looked, previewRows) })

  const current = lookedAt !== null && lookedAt.trim() === sql.trim()
  const draft: TransformationDraft = {
    id: id.trim(),
    name: name.trim() === '' ? null : name.trim(),
    description: description.trim() === '' ? null : description.trim(),
    sql,
    columns: columns.map((column) => ({
      name: column.name,
      dataKind: column.dataKind,
      isNullable: !column.required && !column.isMergeKey,
      maxLength: sizeToSend(column.dataKind, column.size).maxLength ?? null,
      precision: sizeToSend(column.dataKind, column.size).precision ?? null,
      scale: sizeToSend(column.dataKind, column.size).scale ?? null,
    })),
    mergeKeyColumns: columns.filter((column) => column.isMergeKey).map((column) => column.name),
    identityColumn: hasIdentityKey ? identityName : null,
  }

  // The server decides what a name can be. This keeps the form from sending what it would refuse.
  const identityFault = !hasIdentityKey
    ? null
    : identityName === ''
      ? 'Give the identity key a name.'
      : columns.some((column) => column.name.toLowerCase() === identityName.toLowerCase())
        ? `The SQL returns a column named ${identityName}. Give the identity key another name.`
        : null
  const ready = current && draft.id !== '' && draft.mergeKeyColumns.length > 0 && identityFault === null
  const back = existing
    ? `/data-transformation/transformations/${encodeURIComponent(existing.id)}`
    : '/data-transformation'

  const update = (index: number, change: Partial<ColumnDraft>) =>
    setColumns((before) => before.map((column, at) => (at === index ? { ...column, ...change } : column)))

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <Link className="back-link" to={back}>
            <ChevronLeftIcon />
            {existing ? existing.id : 'Refresh history'}
          </Link>
          <div className="detail-title">
            <h2>{existing ? `Change ${existing.id}` : 'New transformation'}</h2>
          </div>
          <p className="muted">
            {existing
              ? 'The name, the description, and the SQL can be changed, columns can be added after the ones it has, and it can be given an identity key. Its table keeps its rows until the next refresh, which brings it to what the SQL then returns.'
              : 'One SELECT statement, in the SQL of the database, whose rows are published in a table of the warehouse. It can read registered datasets, references, and the tables of other transformations.'}
          </p>
        </div>
      </header>

      <div className="detail-body editor">
        <div className="field-row even">
          <div className="field">
            <label htmlFor={`${formId}-id`}>ID</label>
            <input
              id={`${formId}-id`}
              type="text"
              className="mono"
              value={id}
              disabled={existing !== null}
              autoComplete="off"
              spellCheck={false}
              onChange={(event) => setId(event.target.value)}
            />
            <p className="field-hint">
              {existing ? (
                'The ID is what the table is called and what other transformations read, so it cannot be changed.'
              ) : (
                <>
                  Lower-case letters, digits, and underscores. The table is{' '}
                  <span className="mono">warehouse.{id.trim() === '' ? 'ID' : id.trim()}</span>, so the ID cannot be
                  changed later.
                </>
              )}
            </p>
          </div>
          <div className="field">
            <label htmlFor={`${formId}-name`}>Name</label>
            <input id={`${formId}-name`} type="text" value={name} onChange={(event) => setName(event.target.value)} />
            <p className="field-hint">What people call it. It can be left out, and changed at any time.</p>
          </div>
        </div>

        <div className="field">
          <label htmlFor={`${formId}-description`}>Description</label>
          <textarea
            id={`${formId}-description`}
            rows={3}
            maxLength={maxDescriptionLength}
            aria-describedby={`${formId}-description-hint`}
            value={description}
            onChange={(event) => setDescription(event.target.value)}
          />
          <p className="field-hint" id={`${formId}-description-hint`}>
            What it is for, in a few sentences, with line breaks where you want them. It can be left out, and changed at
            any time.
          </p>
        </div>

        <div className="field">
          <label id={`${formId}-sql`}>SQL</label>
          <Suspense fallback={<div className="sql-editor sql-editor-loading" />}>
            <SqlEditor
              labelledBy={`${formId}-sql`}
              value={sql}
              engine={database.data?.engine}
              tables={tables}
              fault={fault}
              placeholder="SELECT order_id, customer, amount FROM source_erp.orders"
              onChange={setSql}
            />
          </Suspense>
          <div className="editor-actions">
            {/* It can be asked again whenever the SQL is edited, and also when it is not, for rows that may have changed since. */}
            <button
              type="button"
              className="button"
              disabled={sql.trim() === '' || look.isPending}
              onClick={() => look.mutate(sql)}
            >
              {look.isPending ? 'Previewing…' : 'Preview'}
            </button>
            <span className="field-hint">
              The database says what the SQL returns and reads, and runs it for its first rows. Nothing is kept.
            </span>
          </div>
          {look.isError && <ErrorNote error={look.error} />}
        </div>

        {lookedAt !== null && (
          <>
            {!current && (
              <div className="note warning" role="status">
                <p>The SQL has changed since it was previewed. Preview it again before going on.</p>
              </div>
            )}

            <h3>Columns</h3>
            <div className="panel">
              <table className="grid plain column-settings">
                <thead>
                  <tr>
                    <th scope="col"><span className="th-label">Column</span></th>
                    <th scope="col"><span className="th-label">Kind of value</span></th>
                    <th scope="col"><span className="th-label">Size</span></th>
                    <th scope="col"><span className="th-label">Must have a value</span></th>
                    <th scope="col"><span className="th-label">Merge key</span></th>
                  </tr>
                </thead>
                <tbody>
                  {columns.map((column, index) => (
                    <tr key={column.name}>
                      <td className="mono">{column.name}</td>
                      <td>{column.dataKind}</td>
                      <td>
                        {column.fixed ? (
                          <span className="muted">{sizeText(column)}</span>
                        ) : (
                          <ColumnSizeFields
                            dataKind={column.dataKind}
                            size={column.size}
                            describes={`of column ${column.name}`}
                            onChange={(size) => update(index, { size })}
                          />
                        )}
                      </td>
                      <td>
                        <input
                          type="checkbox"
                          aria-label={`Column ${column.name} must have a value`}
                          checked={column.required || column.isMergeKey}
                          disabled={column.fixed || column.isMergeKey}
                          onChange={(event) => update(index, { required: event.target.checked })}
                        />
                      </td>
                      <td>
                        <input
                          type="checkbox"
                          aria-label={`Column ${column.name} is part of the merge key`}
                          checked={column.isMergeKey}
                          disabled={existing !== null}
                          onChange={(event) => update(index, { isMergeKey: event.target.checked })}
                        />
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <p className="field-hint">
              The merge key tells one row from another: a refresh changes the row that has the same merge key, adds the
              ones that are new, and deletes the ones the SQL no longer returns. The database does not always know how long text can be or whether a column can be
              empty, so those are yours to say.
              {existing && ' The columns it already has cannot be changed, and neither can its merge key.'}
            </p>

            <h3>Identity key</h3>
            <label className="check-field">
              <input
                type="checkbox"
                checked={hasIdentityKey}
                disabled={keyIsFixed}
                onChange={(event) => setHasIdentityKey(event.target.checked)}
              />
              <span>Add identity primary key</span>
            </label>
            {hasIdentityKey && (
              <div className="field identity-key-name">
                <label htmlFor={`${formId}-identity`}>Column name</label>
                <input
                  id={`${formId}-identity`}
                  type="text"
                  className="mono"
                  value={identityName}
                  disabled={keyIsFixed}
                  autoComplete="off"
                  spellCheck={false}
                  aria-describedby={`${formId}-identity-hint`}
                  onChange={(event) => setTypedIdentityName(event.target.value)}
                />
                {identityFault !== null && (
                  <p className="field-error" role="alert">
                    {identityFault}
                  </p>
                )}
              </div>
            )}
            <p className="field-hint" id={`${formId}-identity-hint`}>
              {keyIsFixed
                ? 'The table has this column as its primary key, numbered by the database. It cannot be taken away or given another name.'
                : 'A column the database numbers from 1, which is the primary key of the table in place of the merge key. The SQL does not return it and a refresh never writes it: a row keeps its number for as long as the SQL returns its merge key, and the merge key stays unique.'}
              {!keyIsFixed && existing && hasIdentityKey && ' The rows the table holds are numbered when the change is made, in an order the database chooses, and the column comes after the ones the table has.'}
              {!keyIsFixed && ' Once it is there it cannot be taken away or given another name.'}
            </p>

            <h3>Rows</h3>
            {!current ? (
              <p className="muted">Preview the SQL again to see its rows.</p>
            ) : rows.isPending ? (
              <Loading label="Running the SQL for its first rows…" />
            ) : rows.isError ? (
              <ErrorNote error={rows.error} onRetry={() => rows.mutate(sql)} />
            ) : rows.data === undefined ? (
              <button type="button" className="button small" onClick={() => rows.mutate(sql)}>
                Run the SQL for its first rows
              </button>
            ) : rows.data.rows.length === 0 ? (
              <p className="muted">The SQL returns no rows at the moment.</p>
            ) : (
              <>
                <div className="panel preview-rows">
                  <table className="grid plain">
                    <thead>
                      <tr>
                        {rows.data.columns.map((column) => (
                          <th key={column.name} scope="col">
                            <span className="th-label">{column.name}</span>
                          </th>
                        ))}
                      </tr>
                    </thead>
                    <tbody>
                      {rows.data.rows.map((row, index) => (
                        <tr key={index}>
                          {rows.data.columns.map((column, cell) => (
                            <ValueCell key={column.name} column={column} value={row[cell]} />
                          ))}
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
                <p className="field-hint">
                  {rows.data.rows.length === rows.data.totalRowCount
                    ? `All ${rows.data.totalRowCount.toLocaleString()} ${rows.data.totalRowCount === 1 ? 'row' : 'rows'} the SQL returns now.`
                    : `The first ${rows.data.rows.length} of the ${rows.data.totalRowCount.toLocaleString()} rows the SQL returns now.`}
                </p>
              </>
            )}

            <h3>Reads</h3>
            {reads.length === 0 ? (
              <p className="muted">Nothing that is registered.</p>
            ) : (
              <ul>
                {reads.map((read) => (
                  <li key={relationText(read.relation)}>
                    {read.kind === 'SourceDataset' ? 'Dataset' : read.kind}{' '}
                    <span className="mono">{relationText(read.relation)}</span>
                  </li>
                ))}
              </ul>
            )}
          </>
        )}

        <div className="editor-actions">
          <button type="button" className="button primary" disabled={!ready} onClick={() => setConfirming(true)}>
            {existing ? 'Change…' : 'Register…'}
          </button>
          <Link className="button" to={back}>
            Cancel
          </Link>
          {current && draft.mergeKeyColumns.length === 0 && <span className="field-hint">Pick at least one column as the merge key.</span>}
        </div>
      </div>

      {confirming && (
        <ConfirmChangeDialog
          title={existing ? `Change transformation ${draft.id}` : `Register transformation ${draft.id}`}
          confirmLabel={existing ? 'Change' : 'Register'}
          whyIsKeptIn="the history of the transformation"
          preview={() => (existing ? previewChangeTransformation(draft) : previewRegisterTransformation(draft))}
          apply={(_, why) => (existing ? changeTransformation(draft, why) : registerTransformation(draft, why))}
          onClose={() => setConfirming(false)}
          onDone={() => {
            void queryClient.invalidateQueries({ queryKey: transformationKeys.all })
            navigate(`/data-transformation/transformations/${encodeURIComponent(draft.id)}`)
          }}
        >
          <p>
            {existing
              ? 'The table keeps the rows it holds. If the SQL or the columns changed, the next refresh empties the table and loads it from the new definition.'
              : 'Registering creates the view, the table, and the procedures of the transformation, and gives it its first validation, Has rows. It copies no rows: the table is empty until the transformation is refreshed.'}
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}
