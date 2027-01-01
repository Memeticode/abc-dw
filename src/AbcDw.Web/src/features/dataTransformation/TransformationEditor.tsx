import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { lazy, Suspense, useId, useMemo, useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router'
import { administrationKeys, getDatabase } from '../../api/administration'
import { ApiError } from '../../api/client'
import { relationText } from '../../api/dataSources'
import { maxDescriptionLength, type RowSet } from '../../api/references'
import {
  changeTransformation,
  getReadable,
  getTransformation,
  inspectSql,
  previewIncrementalRows,
  previewSqlRows,
  previewChangeTransformation,
  previewRegisterTransformation,
  registerTransformation,
  transformationKeys,
  type IncrementalPiece,
  type Transformation,
  type TransformationColumn,
  type TransformationDraft,
  type TransformationRead,
  type TransformationReadable,
} from '../../api/transformations'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { FormatSqlButton } from '../../components/FormatSqlButton'
import type { SqlEditorTable } from '../../components/SqlEditor'
import { ChevronLeftIcon } from '../../components/icons'
import { EnvironmentVariablesHint } from './EnvironmentVariablesHint'
import { ColumnSizeFields } from '../referenceData/ColumnSizeFields'
import { ValueCell } from '../referenceData/ValueField'
import { sizeToSend, type SizeDraft } from '../referenceData/values'
import { howATagIsWritten, tagOf, tagsIn } from './incrementalTags'
import { TagPicker } from './TagPicker'
import { transformationTagKeys } from '../../api/transformationTags'

// The SQL box is fetched when a form that has one opens, so the pages without one do not carry it.
const SqlEditor = lazy(() => import('../../components/SqlEditor').then((module) => ({ default: module.SqlEditor })))

/** A column as it is being decided on: what the database said of it, and what the engineer says. */
interface ColumnDraft {
  name: string
  dataKind: TransformationColumn['dataKind']
  size: SizeDraft
  required: boolean
  isMergeKey: boolean
}

const draftOf = (column: TransformationColumn, isMergeKey: boolean): ColumnDraft => ({
  name: column.name,
  dataKind: column.dataKind,
  size: {
    maxLength: column.maxLength?.toString() ?? '',
    precision: column.precision?.toString() ?? '',
    scale: column.scale?.toString() ?? '',
  },
  required: !column.isNullable,
  isMergeKey,
})

/** How many rows of the SQL are shown when it has been previewed. */
const previewRows = 25

/** What tells one previewed definition from another: its SQL and its incremental SQL. */
const previewKey = (sql: string, incremental: IncrementalPiece[]) => JSON.stringify([sql.trim(), incremental])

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
  const [tagIds, setTagIds] = useState<number[]>(existing?.tags.map((tag) => tag.id) ?? [])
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
  // Its incremental SQL can, which is what it is for.
  const tablesWithItsOwn = useMemo<SqlEditorTable[]>(
    () =>
      (readable.data ?? []).map((each) => ({
        schema: each.relation.schema,
        name: each.relation.name,
        detail: readableText(each),
        columns: each.columns.map((column) => ({ name: column.name, detail: column.dataKind })),
      })),
    [readable.data],
  )

  // Incremental SQL: whether it is allowed, and the piece that was written for each tag, by the
  // tag's name. A piece is kept while its tag is out of the SQL, so that it is there when the tag is back.
  const [allowIncremental, setAllowIncremental] = useState((existing?.incremental.length ?? 0) > 0)
  const [pieces, setPieces] = useState<Record<string, string>>(
    Object.fromEntries((existing?.incremental ?? []).map((piece) => [piece.name ?? '', piece.sql])),
  )
  const tags = useMemo(() => tagsIn(sql), [sql])
  const incremental = useMemo<IncrementalPiece[]>(
    () => (allowIncremental ? tags.names.map((name) => ({ name: name === '' ? null : name, sql: pieces[name] ?? '' })) : []),
    [allowIncremental, tags, pieces],
  )
  const unwritten = incremental.find((piece) => piece.sql.trim() === '')

  // What keeps the tags and the pieces from going together, which the server would refuse.
  const incrementalFault =
    tags.unreadable.length > 0
      ? `${tags.unreadable[0]} is not a tag that can be read. ${howATagIsWritten}`
      : !allowIncremental && tags.names.length > 0
        ? `The SQL has the tag ${tagOf(tags.names[0])}. Tick Allow incremental and give the SQL that stands there, or take the tag out.`
        : allowIncremental && tags.names.length === 0
          ? 'The SQL has no tag yet. Put {incremental} in it where the incremental SQL belongs.'
          : unwritten !== undefined
            ? `Give the incremental SQL for the tag ${tagOf(unwritten.name)}.`
            : null

  // The definition that was last previewed, which the columns below belong to. Another has to be previewed before it can be registered.
  const [lookedAt, setLookedAt] = useState<string | null>(
    existing ? previewKey(existing.sql, existing.incremental) : null,
  )
  // The two queries that came of it, as the server makes them.
  const [queries, setQueries] = useState<{ full: string; incremental: string | null } | null>(
    existing ? { full: existing.fullSql, incremental: existing.incrementalSql } : null,
  )
  const [columns, setColumns] = useState<ColumnDraft[]>(
    existing?.columns.map((column) => draftOf(column, existing.mergeKeyColumns.includes(column.name))) ?? [],
  )
  const [reads, setReads] = useState<TransformationRead[]>(existing?.reads ?? [])
  const [confirming, setConfirming] = useState(false)

  // The identity key: whether the table is to have one, and what it is called. A name that
  // was not typed follows the ID.
  const hasKey = existing !== null && existing.identityColumn !== null
  const [hasIdentityKey, setHasIdentityKey] = useState(hasKey)
  const [typedIdentityName, setTypedIdentityName] = useState<string | null>(existing?.identityColumn ?? null)
  const identityName = (typedIdentityName ?? (id.trim() === '' ? '' : `${id.trim()}_id`)).trim()

  const look = useMutation({
    mutationFn: (asked: { sql: string; incremental: IncrementalPiece[] }) =>
      inspectSql(asked.sql, asked.incremental, existing?.id ?? id.trim()),
    onSuccess: (inspection, asked) => {
      // What was said of a column before is kept when the SQL still returns it.
      setColumns((before) =>
        inspection.columns.map(
          (column) =>
            before.find((each) => each.name === column.name && each.dataKind === column.dataKind) ??
            draftOf(column, false),
        ),
      )
      setReads(inspection.reads)
      setLookedAt(previewKey(asked.sql, asked.incremental))
      setQueries({ full: inspection.fullSql, incremental: inspection.incrementalSql })
      incrementalRows.reset()
      rows.mutate(asked.sql)
    },
  })

  // Where the database could not read the SQL, for as long as the SQL is the one it was asked about.
  const place = look.error instanceof ApiError && look.variables?.sql === sql ? look.error.place : null
  const faultMessage = look.error?.message ?? ''
  const fault = useMemo(
    () => (place === null ? null : { from: place.position, to: place.position + place.length, message: faultMessage }),
    [place, faultMessage],
  )

  // The first rows the SQL returns, which the database runs it for. They are asked for once
  // the SQL has passed, and what goes wrong with them does not stand in the way of the columns.
  const rows = useMutation({ mutationFn: (looked: string) => previewSqlRows(looked, previewRows) })

  // The first rows of the incremental query, against the table as it is, which only a registered transformation has.
  const incrementalRows = useMutation({
    mutationFn: () => previewIncrementalRows(existing!.id, sql, incremental, previewRows),
  })

  const current = lookedAt !== null && lookedAt === previewKey(sql, incremental)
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
    incremental,
    tagIds,
  }

  // The server decides what a name can be. This keeps the form from sending what it would refuse.
  const identityFault = !hasIdentityKey
    ? null
    : identityName === ''
      ? 'Give the identity key a name.'
      : columns.some((column) => column.name.toLowerCase() === identityName.toLowerCase())
        ? `The SQL returns a column named ${identityName}. Give the identity key another name.`
        : null
  const ready =
    current && draft.id !== '' && draft.mergeKeyColumns.length > 0 && identityFault === null && incrementalFault === null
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
          <span className="field-label" id={`${formId}-tags`}>
            <span>Tags</span>
            <span className="field-kind">Optional</span>
          </span>
          <TagPicker labelledBy={`${formId}-tags`} values={tagIds} onChange={setTagIds} />
          <p className="field-hint">
            What it is marked with, such as how far along its data is. They can be changed at any time, and are no part
            of what produces its rows.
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
            <FormatSqlButton sql={sql} engine={database.data?.engine} onFormatted={setSql} />
          </div>
          <EnvironmentVariablesHint />
        </div>

        <h3>Incremental refresh</h3>
        <label className="check-field">
          <input
            type="checkbox"
            checked={allowIncremental}
            onChange={(event) => setAllowIncremental(event.target.checked)}
          />
          <span>Allow incremental</span>
        </label>
        <p className="field-hint">
          An incremental refresh adds and changes the rows that are new, and reads no others. Put the tag{' '}
          <span className="mono">{'{incremental}'}</span> in the SQL where a piece of SQL belongs that stands there only in
          an incremental refresh, and write that piece here. It is usually a condition that reads the table itself, such
          as{' '}
          <span className="mono">
            AND modified_at &gt;= (SELECT max(modified_at) FROM warehouse.{id.trim() === '' ? 'ID' : id.trim()})
          </span>
          . SQL that reads several places takes a tag with a name for each, as{' '}
          <span className="mono">{'{incremental:web}'}</span>.
        </p>
        {allowIncremental &&
          tags.names.map((name) => (
            <div className="field incremental-piece" key={name}>
              <label id={`${formId}-piece-${name}`}>
                Incremental SQL for <span className="mono">{tagOf(name)}</span>
              </label>
              <Suspense fallback={<div className="sql-editor sql-editor-loading" />}>
                <SqlEditor
                  labelledBy={`${formId}-piece-${name}`}
                  value={pieces[name] ?? ''}
                  engine={database.data?.engine}
                  tables={tablesWithItsOwn}
                  placeholder={`AND modified_at >= (SELECT max(modified_at) FROM warehouse.${id.trim() === '' ? 'ID' : id.trim()})`}
                  onChange={(written) => setPieces((before) => ({ ...before, [name]: written }))}
                />
              </Suspense>
            </div>
          ))}
        {incrementalFault !== null && (allowIncremental || tags.names.length > 0 || tags.unreadable.length > 0) && (
          <p className="field-error" role="alert">
            {incrementalFault}
          </p>
        )}

        <div className="editor-actions">
          {/* It can be asked again whenever the SQL is edited, and also when it is not, for rows that may have changed since. */}
          <button
            type="button"
            className="button"
            disabled={sql.trim() === '' || look.isPending || incrementalFault !== null}
            onClick={() => look.mutate({ sql, incremental })}
          >
            {look.isPending ? 'Previewing…' : 'Preview'}
          </button>
          <span className="field-hint">
            The database says what the SQL returns and reads, and runs it for its first rows. Nothing is kept.
          </span>
        </div>
        {look.isError && <ErrorNote error={look.error} />}

        {lookedAt !== null && (
          <>
            {!current && (
              <div className="note warning" role="status">
                <p>The SQL or its incremental SQL has changed since it was previewed. Preview it again before going on.</p>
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
                        <ColumnSizeFields
                          dataKind={column.dataKind}
                          size={column.size}
                          describes={`of column ${column.name}`}
                          onChange={(size) => update(index, { size })}
                        />
                      </td>
                      <td>
                        <input
                          type="checkbox"
                          aria-label={`Column ${column.name} must have a value`}
                          checked={column.required || column.isMergeKey}
                          disabled={column.isMergeKey}
                          onChange={(event) => update(index, { required: event.target.checked })}
                        />
                      </td>
                      <td>
                        <input
                          type="checkbox"
                          aria-label={`Column ${column.name} is part of the merge key`}
                          checked={column.isMergeKey}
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
              {existing &&
                ' Its table keeps its rows when columns are only added after the ones it has. Any other change to its columns or its merge key clears the table, which the change says before it is made.'}
            </p>

            <h3>Identity key</h3>
            <label className="check-field">
              <input
                type="checkbox"
                checked={hasIdentityKey}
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
              A column the database numbers from 1, which is the primary key of the table in place of the merge key. The
              SQL does not return it and a refresh never writes it: a row keeps its number for as long as the SQL returns
              its merge key, and the merge key stays unique.
              {!hasKey && existing && hasIdentityKey && ' The rows the table holds are numbered when the change is made, in an order the database chooses, and the column comes after the ones the table has.'}
              {hasKey && ' Taking it away or giving it another name clears the table, and every row gets a new number when it is next refreshed.'}
            </p>

            {current && queries !== null && queries.incremental !== null && (
              <>
                <h3>Full query</h3>
                <pre className="sql-text">{queries.full.trim()}</pre>
                <p className="field-hint">
                  The SQL without its tags. It returns every row the table is to hold, and is what a reload reads.
                </p>

                <h3>Incremental query</h3>
                <pre className="sql-text">{queries.incremental}</pre>
                <p className="field-hint">
                  The SQL with each tag replaced by its incremental SQL. An incremental refresh adds the rows it returns
                  to the table and changes the ones the table has, and deletes none. The database looks at it when the
                  transformation is {existing ? 'changed' : 'registered'}, with the table as it is to be.
                </p>
                {existing !== null &&
                  (incrementalRows.isPending ? (
                    <Loading label="Running the incremental query for its first rows…" />
                  ) : incrementalRows.isError ? (
                    <ErrorNote error={incrementalRows.error} onRetry={() => incrementalRows.mutate()} />
                  ) : incrementalRows.data === undefined ? (
                    <button type="button" className="button small" onClick={() => incrementalRows.mutate()}>
                      Run the incremental query for its first rows
                    </button>
                  ) : (
                    <PreviewedRows
                      rows={incrementalRows.data}
                      none="The incremental query returns no rows at the moment: an incremental refresh would change nothing."
                      of="the incremental query returns now, against the table as it is"
                    />
                  ))}
              </>
            )}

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
            ) : (
              <PreviewedRows rows={rows.data} none="The SQL returns no rows at the moment." of="the SQL returns now" />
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
          confirmWithWarningsLabel="Change and clear"
          warningsTitle="This change clears tables."
          warningsNote="The rows are deleted now. The tables stay empty until they are refreshed."
          whyIsKeptIn="the history of the transformation"
          preview={() => (existing ? previewChangeTransformation(draft) : previewRegisterTransformation(draft))}
          apply={(plan, why) =>
            existing ? changeTransformation(draft, why, plan.warnings.length > 0) : registerTransformation(draft, why)
          }
          onClose={() => setConfirming(false)}
          onDone={() => {
            void queryClient.invalidateQueries({ queryKey: transformationKeys.all })
            // Each tag says how many transformations it marks.
            void queryClient.invalidateQueries({ queryKey: transformationTagKeys.all })
            navigate(`/data-transformation/transformations/${encodeURIComponent(draft.id)}`)
          }}
        >
          <p>
            {existing
              ? 'The table keeps the rows it holds when the change allows it, and the next refresh brings them to what the new definition returns. A change it cannot take with its rows in it clears it, which is said here before anything is done.'
              : 'Registering creates the view, the table, and the procedures of the transformation, and gives it its first validation, Has rows. It copies no rows: the table is empty until the transformation is refreshed.'}
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}

/** The first rows a query returned, with how many it returns in all, or that it returns none. */
function PreviewedRows({ rows, none, of }: { rows: RowSet; none: string; of: string }) {
  if (rows.rows.length === 0) return <p className="muted">{none}</p>
  return (
    <>
      <div className="panel preview-rows">
        <table className="grid plain">
          <thead>
            <tr>
              {rows.columns.map((column) => (
                <th key={column.name} scope="col">
                  <span className="th-label">{column.name}</span>
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {rows.rows.map((row, index) => (
              <tr key={index}>
                {rows.columns.map((column, cell) => (
                  <ValueCell key={column.name} column={column} value={row[cell]} />
                ))}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <p className="field-hint">
        {rows.rows.length === rows.totalRowCount
          ? `All ${rows.totalRowCount.toLocaleString()} ${rows.totalRowCount === 1 ? 'row' : 'rows'} ${of}.`
          : `The first ${rows.rows.length} of the ${rows.totalRowCount.toLocaleString()} rows ${of}.`}
      </p>
    </>
  )
}
