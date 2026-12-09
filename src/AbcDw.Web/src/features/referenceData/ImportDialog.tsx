import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useEffect, useId, useMemo, useReducer, useRef, useState, type FormEvent } from 'react'
import {
  checkImport,
  importRows,
  queryKeys,
  type ImportMode,
  type ImportProblem,
  type ImportResult,
  type ImportRows,
  type Reference,
} from '../../api/references'
import { errorText } from '../../api/client'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { ImportFile } from './ImportFile'
import { ImportGrid } from './ImportGrid'
import {
  canReadWith,
  changeGrid,
  csvOptionsOf,
  emptyGrid,
  howWritten,
  isEmptyRow,
  readFileText,
  usualFileSettings,
  writableColumns,
  type ChosenFile,
} from './importText'

interface ImportDialogProps {
  reference: Reference
  /** Where the rows come from: a grid they are typed or pasted into, or a file. */
  from: 'grid' | 'file'
  onClose: () => void
}

/** What is asked of the server as the dialog stands. */
interface Asked {
  rows: ImportRows
  /** How many rows of the grid have something in them. Null for the rows of a file, which only the server counts. */
  filled: number | null
}

/** What a check or an import was asked for. Its answer holds for as long as the dialog still asks the same. */
interface Asking {
  asked: Asked
  mode: ImportMode
}

/** How the check or the import that ended last came out: with an answer, or with an error. */
interface Outcome {
  asking: Asking
  result?: ImportResult
  error?: unknown
}

const modes: { value: ImportMode; title: string; says: string }[] = [
  {
    value: 'AddOrChange',
    title: 'Add and change',
    says: 'Rows that are new are added, and rows that are there are changed where their values differ. The other rows stay.',
  },
  {
    value: 'Add',
    title: 'Add only',
    says: 'Every row is added. Nothing is imported when the key of one of them is already there.',
  },
  {
    value: 'Replace',
    title: 'Replace everything',
    says: 'As add and change, and the rows that are not given are removed, so the reference holds these rows and no others.',
  },
]

const count = (number: number, one: string, many: string) => `${number.toLocaleString()} ${number === 1 ? one : many}`

/**
 * Brings many rows into a reference in one go: rows that are typed or pasted into a grid, or
 * the rows of a file. The rows are checked first, which changes nothing and says what the
 * import would add, change, leave as it is, and remove, or what is wrong with which row. Only
 * rows that came through the check can be imported, and then all of them are or none.
 */
export function ImportDialog({ reference, from, onClose }: ImportDialogProps) {
  const queryClient = useQueryClient()
  const formId = useId()
  const answer = useRef<HTMLDivElement>(null)
  const columns = useMemo(() => writableColumns(reference.columns), [reference.columns])

  // A row that is given cannot be matched with one that is there when the database fills in the key.
  const canOnlyAdd = reference.columns.some((column) => column.isIdentity && reference.keyColumns.includes(column.name))

  const [grid, change] = useReducer(changeGrid, columns.length, (width) => ({ rows: emptyGrid(width), note: null }))
  const [file, setFile] = useState<ChosenFile | null>(null)
  const [unreadable, setUnreadable] = useState<string | null>(null)
  const [settings, setSettings] = useState(usualFileSettings)
  const [mode, setMode] = useState<ImportMode>(canOnlyAdd ? 'Add' : 'AddOrChange')
  const [comment, setComment] = useState('')
  const [outcome, setOutcome] = useState<Outcome | null>(null)

  // What was typed to confirm counts for the answer it was typed under and for no other.
  const [typed, setTyped] = useState<{ text: string; under: Outcome | null }>({ text: '', under: null })

  // What there is to send now, or null when there is nothing yet. It is made anew only when
  // the rows or how they are read change, which is how an answer is known to be about them.
  const asked = useMemo<Asked | null>(() => {
    if (from === 'file') {
      return file !== null && canReadWith(settings)
        ? {
            rows: {
              csv: { text: file.text, ...csvOptionsOf(settings) },
              columns: settings.hasHeader ? undefined : columns.map((column) => column.name),
            },
            filled: null,
          }
        : null
    }

    // An empty cell is no value. The rows are sent as far as the last one with something in
    // it, the empty ones among them too: the server passes those over, and so every row is
    // the same row here and there, which is how what is wrong with one is found in the grid.
    const last = grid.rows.findLastIndex((cells) => !isEmptyRow(cells))
    return last >= 0
      ? {
          rows: {
            columns: columns.map((column) => column.name),
            rows: grid.rows.slice(0, last + 1).map((cells) => cells.map((cell) => (cell === '' ? null : cell))),
          },
          filled: grid.rows.filter((cells) => !isEmptyRow(cells)).length,
        }
      : null
  }, [from, file, settings, grid.rows, columns])

  const check = useMutation({
    mutationFn: (asking: Asking) => checkImport(reference.id, { mode: asking.mode, ...asking.asked.rows }),
  })
  const make = useMutation({
    mutationFn: (asking: Asking) =>
      importRows(reference.id, {
        mode: asking.mode,
        comment: comment.trim() === '' ? undefined : comment,
        ...asking.asked.rows,
      }),
    onSuccess: async (result) => {
      if (result.imported) {
        // The rows, the history, and the list of changes of this reference are all out of date now.
        await queryClient.invalidateQueries({ queryKey: queryKeys.reference(reference.id) })
      }
    },
  })

  // Of several checks that were asked for, only the one asked for last says how it came out,
  // so an answer that is late never takes the place of a newer one.
  const checkNow = check.mutate
  const importNow = make.mutate
  const ask = (asking: Asking, send: typeof checkNow) =>
    send(asking, {
      onSuccess: (result) => setOutcome({ asking, result }),
      onError: (error) => setOutcome({ asking, error }),
    })

  // An import that was made stays the answer. Any other answer holds only while the dialog
  // still asks what it was an answer to.
  const done = outcome?.result?.imported ? outcome.result : null
  const isOfNow = outcome !== null && outcome.asking.asked === asked && outcome.asking.mode === mode
  const result = done ?? (isOfNow ? (outcome.result ?? null) : null)
  const failure = isOfNow && outcome.result === undefined ? outcome.error : null
  const isBusy = check.isPending || make.isPending

  // What is to be imported can be changed while it is checked: the answer to what was asked
  // before no longer counts then. It cannot be once it is being imported.
  const isLocked = make.isPending || done !== null

  const canBeMade = result !== null && result.problems.length === 0
  const changes = result === null ? 0 : result.added + result.changed + result.removed
  const toRemove = canBeMade && mode === 'Replace' ? result.removed : 0
  const isConfirmed = toRemove === 0 || (typed.under === outcome && typed.text === reference.id)

  // A file is checked as soon as it is chosen and whenever how it is read is changed, so that
  // the rows it was read as are there to see. Rows that are typed are checked when asked.
  useEffect(() => {
    if (from === 'file' && asked !== null) {
      const asking = { asked, mode }
      checkNow(asking, {
        onSuccess: (result) => setOutcome({ asking, result }),
        onError: (error) => setOutcome({ asking, error }),
      })
    }
  }, [from, asked, mode, checkNow])

  // What the check found is below everything else, so it is brought into view when it arrives.
  useEffect(() => {
    if (result !== null) {
      answer.current?.scrollIntoView({ block: 'nearest' })
    }
  }, [result])

  // What the last check of the grid found wrong, where the grid still holds what was checked.
  // A cell that has been typed in since is taken to be put right until the next check says,
  // so one fault can be seen to after another without checking again in between.
  const standing = useMemo(() => {
    const before = outcome?.asking
    if (from !== 'grid' || result !== null || outcome?.result === undefined || before === undefined || before.mode !== mode) {
      return []
    }

    const sent = before.asked.rows
    if (!('rows' in sent)) {
      return []
    }

    return outcome.result.problems.filter((problem) => {
      const was = problem.line === null ? undefined : sent.rows[problem.line - 1]
      const now = problem.line === null ? undefined : grid.rows[problem.line - 1]
      if (was === undefined || now === undefined) {
        return false
      }

      const isAsItWas = (at: number) => (now[at] === '' ? null : now[at]) === was[at]
      const at = problem.column === null ? -1 : sent.columns.indexOf(problem.column)
      return at >= 0 ? isAsItWas(at) : was.every((_, each) => isAsItWas(each))
    })
  }, [from, result, outcome, mode, grid.rows])

  // A row of the grid is on the line of its place there, counted from 1.
  const problemsByGridRow = useMemo(() => {
    const byRow = new Map<number, ImportProblem[]>()
    for (const problem of result?.problems ?? standing) {
      if (problem.line !== null) {
        byRow.set(problem.line - 1, [...(byRow.get(problem.line - 1) ?? []), problem])
      }
    }

    return byRow
  }, [result, standing])

  /** Where a problem is, in words: the row of the grid, or the line of the file. */
  const where = (problem: ImportProblem) =>
    problem.line === null ? '' : `${from === 'grid' ? 'Row' : 'Line'} ${problem.line.toLocaleString()}`

  const choose = async (chosen: File) => {
    setUnreadable(null)
    try {
      setFile({ name: chosen.name, size: chosen.size, text: await readFileText(chosen) })
    } catch (error) {
      setFile(null)
      setUnreadable(errorText(error))
    }
  }

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (done !== null) {
      onClose()
      return
    }

    if (asked === null || isBusy) {
      return
    }

    if (!canBeMade) {
      ask({ asked, mode }, checkNow)
    } else if (changes > 0 && isConfirmed) {
      ask({ asked, mode }, importNow)
    }
  }

  const written = howWritten(columns)
  const filledRows = asked?.filled ?? 0

  return (
    <Dialog
      title={from === 'grid' ? `Paste rows into ${reference.id}` : `Import a file into ${reference.id}`}
      wide
      onClose={onClose}
    >
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body import">
          {done !== null ? (
            <ImportCounts result={done} mode={mode} isDone />
          ) : columns.length === 0 ? (
            <p className="muted">
              The database fills in every column of this reference, so there is no value to give a row and nothing to import.
            </p>
          ) : (
            <>
              {from === 'grid' ? (
                <>
                  <div className="import-grid-bar">
                    <span className="muted">
                      {filledRows === 0
                        ? 'Type the rows, or paste cells copied from a spreadsheet into the cell they start at.'
                        : count(filledRows, 'row', 'rows')}
                    </span>
                    <button
                      type="button"
                      className="link-button"
                      disabled={isLocked || filledRows === 0}
                      onClick={() => change({ type: 'clear' })}
                    >
                      Clear
                    </button>
                  </div>
                  <ImportGrid
                    columns={columns}
                    keyColumns={reference.keyColumns}
                    rows={grid.rows}
                    onChange={change}
                    problems={problemsByGridRow}
                    disabled={isLocked}
                  />
                  {grid.note !== null && (
                    <div className="note warning" role="status">
                      <p>{grid.note}</p>
                    </div>
                  )}
                </>
              ) : (
                <ImportFile
                  file={file}
                  unreadable={unreadable}
                  settings={settings}
                  columnsWhenUnnamed={columns.map((column) => column.name)}
                  read={result}
                  onFile={(chosen) => void choose(chosen)}
                  onSettings={setSettings}
                  disabled={isLocked}
                />
              )}
              <p className="field-hint import-hint">
                An empty cell holds no value.
                {written.length > 0 && ` A value is written in one way only: ${written.join(', ')}.`}
              </p>

              <fieldset className="import-modes">
                <legend>Rows that are already there</legend>
                {modes.map((each) => (
                  <label key={each.value} className="import-mode">
                    <input
                      type="radio"
                      name={`${formId}-mode`}
                      checked={mode === each.value}
                      disabled={isLocked || (canOnlyAdd && each.value !== 'Add')}
                      onChange={() => setMode(each.value)}
                    />
                    <span>
                      <strong>{each.title}</strong>
                      <span className="field-hint">{each.says}</span>
                    </span>
                  </label>
                ))}
                {canOnlyAdd && (
                  <p className="field-hint">
                    Rows of this reference can only be added: the database fills in its key, so a row that is given cannot
                    be matched with one that is there.
                  </p>
                )}
              </fieldset>

              <div className="field">
                <label htmlFor={`${formId}-comment`}>
                  <span>Comment</span>
                  <span className="field-kind">Optional</span>
                </label>
                <textarea
                  id={`${formId}-comment`}
                  rows={2}
                  maxLength={2000}
                  placeholder="Why these rows are imported. It is kept in the history with every row the import touches."
                  value={comment}
                  disabled={isLocked}
                  onChange={(event) => setComment(event.target.value)}
                />
              </div>

              <div ref={answer} className="import-answer">
                {failure !== null && <ErrorNote error={failure} />}
                {result === null ? (
                  standing.length > 0 && <ImportProblems problems={standing} where={where} isFromBefore />
                ) : result.problems.length > 0 ? (
                  <ImportProblems problems={result.problems} hasMore={result.hasMoreProblems} where={where} />
                ) : (
                  <ImportCounts result={result} mode={mode} />
                )}
                {toRemove > 0 && (
                  <div className="field">
                    <label htmlFor={`${formId}-confirm`}>
                      <span>
                        This removes {count(toRemove, 'row that was', 'rows that were')} not given. Type{' '}
                        <strong className="mono">{reference.id}</strong> to confirm
                      </span>
                    </label>
                    <input
                      id={`${formId}-confirm`}
                      type="text"
                      className="mono"
                      value={typed.under === outcome ? typed.text : ''}
                      autoComplete="off"
                      spellCheck={false}
                      disabled={isLocked}
                      onChange={(event) => setTyped({ text: event.target.value, under: outcome })}
                    />
                  </div>
                )}
              </div>
            </>
          )}
        </div>

        <footer className="dialog-footer">
          {done === null && (
            <button type="button" className="button" onClick={onClose}>
              Cancel
            </button>
          )}
          <button
            type="submit"
            className={toRemove > 0 ? 'button danger solid' : 'button primary'}
            disabled={done === null && (asked === null || isBusy || (canBeMade && (changes === 0 || !isConfirmed)))}
          >
            {done !== null
              ? 'Close'
              : check.isPending
                ? 'Checking…'
                : make.isPending
                  ? 'Importing…'
                  : !canBeMade
                    ? result === null && standing.length === 0
                      ? 'Check'
                      : 'Check again'
                    : changes === 0
                      ? 'Nothing to import'
                      : 'Import'}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}

interface ImportProblemsProps {
  problems: ImportProblem[]
  /** True when the list is full, so that there may be more. */
  hasMore?: boolean
  /** True for what is left of what an earlier check found, now that some of it has been seen to. */
  isFromBefore?: boolean
  /** Where a problem is, in words. */
  where: (problem: ImportProblem) => string
}

/** What keeps rows from being imported: each thing that is wrong, with the row or line and the column it is wrong in. */
function ImportProblems({ problems, hasMore = false, isFromBefore = false, where }: ImportProblemsProps) {
  return (
    <>
      {isFromBefore ? (
        <div className="note warning" role="status">
          <p>
            {problems.length === 1
              ? 'One thing the last check found is still as it was.'
              : `${problems.length.toLocaleString()} things the last check found are still as they were.`}{' '}
            Check again once everything is put right.
          </p>
        </div>
      ) : (
        <div className="note error" role="alert">
          <p>
            {problems.length === 1 && !hasMore
              ? 'One thing keeps these rows from being imported.'
              : `${problems.length.toLocaleString()}${hasMore ? ' or more' : ''} things keep these rows from being imported.`}{' '}
            Nothing has been changed.
          </p>
        </div>
      )}
      <div className="import-problems">
        <table className="grid plain">
          <thead>
            <tr>
              <th scope="col">
                <span className="th-label">Where</span>
              </th>
              <th scope="col">
                <span className="th-label">Column</span>
              </th>
              <th scope="col">
                <span className="th-label">What is wrong</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {problems.map((problem, at) => (
              <tr key={at}>
                <td>{where(problem)}</td>
                <td className="mono">{problem.column}</td>
                <td className="import-problem">{problem.message}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {hasMore && (
        <p className="field-hint import-hint">Only the first {problems.length.toLocaleString()} are listed. There may be more.</p>
      )}
    </>
  )
}

interface ImportCountsProps {
  /** An answer with nothing wrong in it. */
  result: ImportResult
  mode: ImportMode
  /** True for what an import did, and false for what a check says it would do. */
  isDone?: boolean
}

/** How many rows an import adds, changes, leaves as they are, and removes: what a check says it would, or what it did. */
function ImportCounts({ result, mode, isDone = false }: ImportCountsProps) {
  const changes = result.added + result.changed + result.removed
  return (
    <div className={isDone ? 'note ok' : 'note'} role="status">
      <p>
        {isDone
          ? 'The rows are imported.'
          : changes === 0
            ? `${count(result.rows, 'row was', 'rows were')} read, and the reference already holds ${result.rows === 1 ? 'it' : 'them all'} as given. There is nothing to import.`
            : `${count(result.rows, 'row was', 'rows were')} read. Nothing is changed until you import.`}
      </p>
      <dl className="import-counts">
        <div>
          <dt>{isDone ? 'Added' : 'To add'}</dt>
          <dd>{result.added.toLocaleString()}</dd>
        </div>
        <div>
          <dt>{isDone ? 'Changed' : 'To change'}</dt>
          <dd>{result.changed.toLocaleString()}</dd>
        </div>
        <div>
          <dt>{isDone ? 'Left as they were' : 'Already the same'}</dt>
          <dd>{result.unchanged.toLocaleString()}</dd>
        </div>
        {mode === 'Replace' && (
          <div>
            <dt>{isDone ? 'Removed' : 'To remove'}</dt>
            <dd>{result.removed.toLocaleString()}</dd>
          </div>
        )}
      </dl>
    </div>
  )
}
