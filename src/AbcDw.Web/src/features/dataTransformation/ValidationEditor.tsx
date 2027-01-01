import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { lazy, Suspense, useId, useMemo, useRef, useState } from 'react'
import { Link, useNavigate } from 'react-router'
import { administrationKeys, getDatabase } from '../../api/administration'
import { ApiError } from '../../api/client'
import { kindAndSize } from '../../api/dataKinds'
import { relationText } from '../../api/dataSources'
import {
  getReadable,
  transformationKeys,
  type Transformation,
  type TransformationColumn,
  type TransformationRead,
  type TransformationReadable,
} from '../../api/transformations'
import {
  addValidation,
  changeValidation,
  getValidation,
  inspectValidationSql,
  previewAddValidation,
  previewChangeValidation,
  previewValidationRows,
  validationKeys,
  type Validation,
  type ValidationDraft,
  type ValidationLevel,
  type ValidationSeverity,
} from '../../api/validations'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { FormatSqlButton } from '../../components/FormatSqlButton'
import type { SqlEditorTable } from '../../components/SqlEditor'
import { ChevronLeftIcon } from '../../components/icons'
import { ValueCell } from '../referenceData/ValueField'
import { EnvironmentVariablesHint } from './EnvironmentVariablesHint'
import { validationPathOf, validationsPathOf } from './paths'
import { useValidationsChanged } from './useValidationsChanged'
import { levelText, returnedText } from './validationText'

// The SQL box is fetched when a form that has one opens, so the pages without one do not carry it.
const SqlEditor = lazy(() => import('../../components/SqlEditor').then((module) => ({ default: module.SqlEditor })))

/** How many of the rows the SQL returns are shown when it has been previewed. */
const previewRows = 25

const levels: ValidationLevel[] = ['Row', 'Aggregate']

const severities: { id: ValidationSeverity; title: string }[] = [
  { id: 'Error', title: 'While it fails, the transformation is invalid.' },
  { id: 'Warning', title: 'While it fails, the transformation has warnings.' },
]

/** What something a validation may read is, in the few words shown beside its name while SQL is written. */
function readableText(readable: TransformationReadable, ownId: string) {
  if (readable.kind === 'SourceDataset') return `dataset of ${readable.sourceId}`
  if (readable.kind === 'Transformation') return readable.id === ownId ? 'this transformation' : 'transformation'
  return readable.relation.name === readable.id ? 'reference' : `changes of reference ${readable.id}`
}

/** The form for a validation that is yet to be added to a transformation. */
export function NewValidation({ transformation }: { transformation: Transformation }) {
  return <Editor transformation={transformation} existing={null} />
}

/** The form for changing the validation the address names. */
export function ChangeValidation({ transformation, number }: { transformation: Transformation; number: number }) {
  const id = transformation.id
  const validation = useQuery({ queryKey: validationKeys.one(id, number), queryFn: () => getValidation(id, number) })

  if (validation.isPending) {
    return <Loading label="Loading the validation…" />
  }

  if (validation.isError) {
    return (
      <div className="pad">
        <ErrorNote error={validation.error} onRetry={() => validation.refetch()} />
      </div>
    )
  }

  return <Editor key={`${number}/${validation.data.revision}`} transformation={transformation} existing={validation.data} />
}

/**
 * Defines a validation of a transformation, or changes one, inside the tab of its
 * validations. The database looks at the SQL first: it says what the SQL returns and reads,
 * and whether it can be a validation of the level that was chosen, and runs it for what
 * fails now. Nothing is saved until the steps have been shown and confirmed.
 */
function Editor({ transformation, existing }: { transformation: Transformation; existing: Validation | null }) {
  const formId = useId()
  const id = transformation.id
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const changed = useValidationsChanged(id)
  const table = relationText(transformation.table)
  const [name, setName] = useState(existing?.name ?? '')
  const [description, setDescription] = useState(existing?.description ?? '')
  const [level, setLevel] = useState<ValidationLevel>(existing?.level ?? 'Row')
  const [severity, setSeverity] = useState<ValidationSeverity>(existing?.severity ?? 'Error')
  const [sql, setSql] = useState(existing?.sql ?? levelText.Row.starter(table))
  const text = levelText[level]

  // The engine decides which keywords and functions the SQL box offers. Until it is known, standard SQL is offered.
  const database = useQuery({ queryKey: administrationKeys.database, queryFn: getDatabase, staleTime: Infinity })
  // The names the SQL box offers: everything a validation may read, the transformation's own table among it.
  const readable = useQuery({ queryKey: transformationKeys.readable, queryFn: getReadable })
  const tables = useMemo<SqlEditorTable[]>(
    () =>
      (readable.data ?? []).map((each) => ({
        schema: each.relation.schema,
        name: each.relation.name,
        detail: readableText(each, id),
        columns: each.columns.map((column) => ({ name: column.name, detail: column.dataKind })),
      })),
    [readable.data, id],
  )

  // The SQL that was last previewed, which what is shown below belongs to. Other SQL has to be previewed before it can be saved.
  const [lookedAt, setLookedAt] = useState<string | null>(existing?.sql ?? null)
  const [columns, setColumns] = useState<TransformationColumn[]>(existing?.columns ?? [])
  const [reads, setReads] = useState<TransformationRead[]>(existing?.reads ?? [])
  const [confirming, setConfirming] = useState(false)
  const saved = useRef<Validation | null>(null)

  // What fails now, which the database runs the SQL for. It is asked for once the SQL has
  // passed, and what goes wrong with it does not stand in the way of saving the SQL.
  const rows = useMutation({ mutationFn: (looked: string) => previewValidationRows(id, level, looked, previewRows) })
  const look = useMutation({
    mutationFn: (asked: string) => inspectValidationSql(id, level, asked),
    onSuccess: (inspection, asked) => {
      setColumns(inspection.columns)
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

  // The level decides what the SQL has to return, so what the database said of it at the
  // other level no longer holds. SQL that is still the start of the other level is swapped
  // for the start of this one, and SQL that was written is left as it is.
  const chooseLevel = (chosen: ValidationLevel) => {
    if (chosen === level) return
    if (sql === text.starter(table)) setSql(levelText[chosen].starter(table))
    setLevel(chosen)
    setLookedAt(null)
    look.reset()
    rows.reset()
  }

  const current = lookedAt !== null && lookedAt.trim() === sql.trim()
  const draft: ValidationDraft = {
    name: name.trim(),
    description: description.trim() === '' ? null : description.trim(),
    level,
    severity,
    sql,
  }
  const ready = current && draft.name !== ''
  const back = existing ? validationPathOf(id, existing.number) : validationsPathOf(id)

  return (
    <div className="tab-content">
      <div className="validation-header">
        <div>
          <Link className="back-link" to={back}>
            <ChevronLeftIcon />
            {existing ? `Validation ${existing.number}` : 'Validations'}
          </Link>
          <div className="detail-title">
            <h3>{existing ? `Change validation ${existing.number}` : 'New validation'}</h3>
          </div>
          {level === 'Row' ? (
            <p className="muted">
              One SELECT statement that returns the rows of <span className="mono">{table}</span> that fail the check.
              It passes when it returns none. It has to return{' '}
              {transformation.mergeKeyColumns.length === 1 ? 'the merge key column' : 'the merge key columns'}{' '}
              <span className="mono">{transformation.mergeKeyColumns.join(', ')}</span>, and can read datasets, references,
              and the tables of other transformations beside that table.
            </p>
          ) : (
            <p className="muted">
              One SELECT statement that aggregates the rows of <span className="mono">{table}</span> and keeps what
              fails the check, which is what HAVING is for. It passes when it returns no rows. It can read datasets,
              references, and the tables of other transformations beside that table.
            </p>
          )}
        </div>
      </div>

      <div className="detail-body editor">
        <div className="field-row even">
          <div className="field">
            <label htmlFor={`${formId}-name`}>Name</label>
            <input
              id={`${formId}-name`}
              type="text"
              value={name}
              placeholder={text.exampleName}
              onChange={(event) => setName(event.target.value)}
            />
            <p className="field-hint">What it checks, in a few words. It is what the validation is listed as.</p>
          </div>
          <div className="field">
            <label htmlFor={`${formId}-description`}>Description</label>
            <input
              id={`${formId}-description`}
              type="text"
              value={description}
              onChange={(event) => setDescription(event.target.value)}
            />
            <p className="field-hint">What it is for. It can be left out.</p>
          </div>
        </div>

        <div className="field-row even">
          <div className="field">
            <span className="field-label" id={`${formId}-level`}>
              Level
            </span>
            <div className="choice" role="group" aria-labelledby={`${formId}-level`}>
              {levels.map((each) => (
                <button
                  key={each}
                  type="button"
                  title={levelText[each].title}
                  aria-pressed={level === each}
                  disabled={existing !== null}
                  onClick={() => chooseLevel(each)}
                >
                  {levelText[each].label}
                </button>
              ))}
            </div>
            <p className="field-hint">
              {existing !== null
                ? 'The level of a validation cannot be changed. For the other one, remove it and add another.'
                : level === 'Row'
                  ? 'Each row the SQL returns is a row of the table that fails.'
                  : 'The SQL aggregates the rows, and what it returns is what is wrong with them taken together.'}
            </p>
          </div>
          <div className="field">
            <span className="field-label" id={`${formId}-severity`}>
              Severity
            </span>
            <div className="choice" role="group" aria-labelledby={`${formId}-severity`}>
              {severities.map((each) => (
                <button
                  key={each.id}
                  type="button"
                  title={each.title}
                  aria-pressed={severity === each.id}
                  onClick={() => setSeverity(each.id)}
                >
                  {each.id}
                </button>
              ))}
            </div>
            <p className="field-hint">
              While an error fails, the transformation is Invalid. While only warnings fail, it has Warnings. Neither
              stops a refresh.
            </p>
          </div>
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
              placeholder={text.example(table)}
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
            <FormatSqlButton sql={sql} engine={database.data?.engine} onFormatted={setSql} />
            <span className="field-hint">
              The database says what the SQL returns and reads, and runs it for {text.returns} now. Nothing is kept.
            </span>
          </div>
          {level === 'Aggregate' && (
            <p className="field-hint">
              A condition on an aggregate of no rows is not met. While the table is empty,{' '}
              <span className="mono">HAVING MAX(ordered_on) &lt;&gt; CURRENT_DATE</span> returns nothing, so the
              validation passes unless the SQL adds <span className="mono">OR MAX(ordered_on) IS NULL</span>.
            </p>
          )}
          <EnvironmentVariablesHint />
          {look.isError && <ErrorNote error={look.error} />}
        </div>

        {lookedAt !== null && (
          <>
            {!current && (
              <div className="note warning" role="status">
                <p>The SQL has changed since it was previewed. Preview it again before going on.</p>
              </div>
            )}

            <h3>{text.returned} now</h3>
            {!current ? (
              <p className="muted">Preview the SQL again to see {text.returns}.</p>
            ) : rows.isPending ? (
              <Loading label={`Running the SQL for ${text.returns}…`} />
            ) : rows.isError ? (
              <ErrorNote error={rows.error} onRetry={() => rows.mutate(sql)} />
            ) : rows.data === undefined ? (
              <button type="button" className="button small" onClick={() => rows.mutate(sql)}>
                Run the SQL for {text.returns}
              </button>
            ) : rows.data.rows.length === 0 ? (
              <p className="muted">{returnedText(level, 0)} at the moment, so it would pass.</p>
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
                  {returnedText(level, rows.data.totalRowCount)} now
                  {rows.data.rows.length < rows.data.totalRowCount && `, of which the first ${rows.data.rows.length} are shown`}
                  .
                </p>
              </>
            )}

            <h3>Returns</h3>
            <p className="mono returned-columns">
              {columns
                .map((column) => `${column.name} ${kindAndSize(column.dataKind, column.maxLength, column.precision, column.scale)}`)
                .join(' · ')}
            </p>

            <h3>Reads</h3>
            <ul>
              {reads.map((read) => (
                <li key={relationText(read.relation)}>
                  {read.kind === 'SourceDataset' ? 'Dataset' : read.kind}{' '}
                  <span className="mono">{relationText(read.relation)}</span>
                </li>
              ))}
            </ul>
          </>
        )}

        <div className="editor-actions">
          <button type="button" className="button primary" disabled={!ready} onClick={() => setConfirming(true)}>
            {existing ? 'Change…' : 'Add…'}
          </button>
          <Link className="button" to={back}>
            Cancel
          </Link>
          {current && draft.name === '' && <span className="field-hint">Give it a name that says what it checks.</span>}
        </div>
      </div>

      {confirming && (
        <ConfirmChangeDialog
          title={existing ? `Change validation ${existing.number} of ${id}` : `Add a validation to ${id}`}
          confirmLabel={existing ? 'Change' : 'Add'}
          whyIsKeptIn="the history of the validation"
          preview={() =>
            existing ? previewChangeValidation(id, existing.number, draft) : previewAddValidation(id, draft)
          }
          apply={async (_, why) => {
            saved.current = existing
              ? await changeValidation(id, existing.number, draft, why)
              : await addValidation(id, draft, why)
          }}
          onClose={() => setConfirming(false)}
          onDone={() => {
            const validation = saved.current
            if (validation === null) {
              changed()
              void navigate(validationsPathOf(id))
              return
            }

            // The validation is shown as it was saved, not as it was read before that. What was
            // found of other SQL no longer holds, so it is checked on the way to it.
            queryClient.setQueryData(validationKeys.one(id, validation.number), validation)
            changed()
            void navigate(validationPathOf(id, validation.number), { state: { checkNow: validation.check === null } })
          }}
        >
          <p>
            {existing
              ? 'Its view is made again from the SQL. If the SQL changed, what was found of it no longer holds, and it is checked again right away.'
              : `Adding creates a view that returns ${level === 'Row' ? 'the rows that fail' : 'what fails'}, and records the validation under the next number. It is checked right away, and then each time the transformation is refreshed.`}
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}
