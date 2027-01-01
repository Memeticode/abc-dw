import { keepPreviousData, skipToken, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { isNotSetUp } from '../../api/client'
import { dataKinds, type DataKind } from '../../api/dataKinds'
import { dataSourceKeys } from '../../api/dataSources'
import {
  createFileSource,
  delimiterLabels,
  directoryKeys,
  getDirectoryContents,
  listDirectoryConnections,
  patternTakes,
  previewCreateFileSource,
  previewFile,
  type FilePreviewColumn,
  type FilePreviewRequest,
  type NewFileSource,
} from '../../api/directories'
import { maxDescriptionLength } from '../../api/references'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { commentToSend } from '../referenceData/values'
import { counted, fileGroups, sourceIdOf } from './files'

interface NewFileSourceDialogProps {
  /** The connection the dialog starts with, when it was opened for one. */
  connectionId?: string
  /** The directory under that connection's own that the dialog starts in. */
  directory?: string
  onClose: () => void
  /** Called with the ID of the source once it is made. */
  onCreated: (id: string) => void
}

/** What was said of a column of the file otherwise than it was proposed. */
interface ColumnChoice {
  included?: boolean
  name?: string
  dataKind?: DataKind
  isNullable?: boolean
}

/** The directories a directory can be left for: those on the way to it, itself, and those in it. */
function waysFrom(directory: string, inside: string[]): { path: string; label: string }[] {
  const parts = directory === '' ? [] : directory.split('/')
  const above = parts.map((_, at) => parts.slice(0, at + 1).join('/'))
  return [
    { path: '', label: 'The connection\u2019s own directory' },
    ...above.map((path) => ({ path, label: path })),
    ...inside.map((name) => {
      const path = directory === '' ? name : `${directory}/${name}`
      return { path, label: path }
    }),
  ]
}

/**
 * Makes a source of files in one go. A source of files is one feed: the files of one directory
 * that one pattern takes, read one way into one table. So the dialog asks where the files are,
 * which of them are the source's, how they are read, and which of their columns the table has,
 * each under which name and as which kind of value. One of the files is read as it is said to
 * be written, and shown, each time that is said otherwise, so what is asked for is seen before
 * it is asked. The form stays open under the confirmation, so a source that cannot be made can
 * be put right without choosing its columns again.
 */
export function NewFileSourceDialog({ connectionId, directory: startsIn, onClose, onCreated }: NewFileSourceDialogProps) {
  const formId = useId()
  const queryClient = useQueryClient()
  const connections = useQuery({
    queryKey: directoryKeys.all,
    queryFn: listDirectoryConnections,
    retry: (count, error) => !isNotSetUp(error) && count < 2,
  })

  // Where the files are: a connection, and a directory under its own.
  const [chosenConnection, setChosenConnection] = useState<string | null>(connectionId ?? null)
  const [directory, setDirectory] = useState(startsIn ?? '')
  const connection = chosenConnection ?? connections.data?.[0]?.id ?? ''

  // What was typed, or null where nothing was: what is proposed then follows the file that is looked at.
  const [chosenFile, setChosenFile] = useState<string | null>(null)
  const [typedPattern, setTypedPattern] = useState<string | null>(null)
  const [typedId, setTypedId] = useState<string | null>(null)
  const [description, setDescription] = useState('')
  const [archive, setArchive] = useState('')
  const [writtenDirectory, setWrittenDirectory] = useState('')
  const [rejected, setRejected] = useState('')
  const [reading, setReading] = useState<FilePreviewRequest>({ delimiter: '', quote: '"', hasHeader: true })
  const [choices, setChoices] = useState<Record<string, ColumnChoice>>({})
  const [request, setRequest] = useState<NewFileSource | null>(null)

  // Another directory holds other files, so what was said of the files of the last one is let go.
  const goTo = (nextConnection: string, nextDirectory: string) => {
    setChosenConnection(nextConnection)
    setDirectory(nextDirectory)
    setChosenFile(null)
    setTypedPattern(null)
    setTypedId(null)
    setChoices({})
  }

  const contents = useQuery({
    queryKey: directoryKeys.contents(connection, directory),
    queryFn: connection === '' ? skipToken : () => getDirectoryContents(connection, directory),
    staleTime: 0,
  })

  // Files whose names differ only in their digits are one kind of file, and are proposed together.
  const unread = (contents.data?.files ?? []).filter((file) => file.sourceId === null).map((file) => file.name)
  const groups = fileGroups(unread)
  const file = chosenFile ?? unread[0] ?? ''
  const pattern = typedPattern ?? groups.find((group) => group.files.includes(file))?.pattern ?? file
  const id = typedId ?? sourceIdOf(pattern)

  const preview = useQuery({
    queryKey: directoryKeys.preview(connection, directory, file, reading),
    queryFn: file === '' ? skipToken : () => previewFile(connection, directory, file, reading, 20),
    staleTime: 0,
    placeholderData: keepPreviousData,
  })

  // A column is told by what the first line calls it, or by its place where the first line names none.
  const keyOf = (column: FilePreviewColumn) =>
    reading.hasHeader ? `named:${column.header ?? `#${column.position}`}` : `place:${column.position}`
  const columns = (preview.data?.columns ?? []).map((column, at) => {
    const choice = choices[keyOf(column)] ?? {}

    // A column the first line gives no name cannot be found in another file by its name.
    const unnamed = reading.hasHeader && column.header === null
    return {
      column,
      key: keyOf(column),
      unnamed,
      included: !unnamed && (choice.included ?? true),
      name: choice.name ?? column.name,
      dataKind: choice.dataKind ?? column.dataKind,
      isNullable: choice.isNullable ?? true,
      values: (preview.data?.rows ?? [])
        .map((row) => row[at] ?? null)
        .filter((value) => value !== null)
        .slice(0, 3),
    }
  })
  const choose = (key: string, choice: ColumnChoice) =>
    setChoices((before) => ({ ...before, [key]: { ...before[key], ...choice } }))

  const taken = (contents.data?.files ?? []).filter(
    (each) => pattern.trim() !== '' && patternTakes(pattern.trim(), each.name),
  )
  const ofAnother = taken.filter((each) => each.sourceId !== null)
  const included = columns.filter((column) => column.included)
  const canReview =
    connection !== '' &&
    id.trim() !== '' &&
    pattern.trim() !== '' &&
    preview.data !== undefined &&
    !preview.isPlaceholderData &&
    included.length > 0 &&
    included.every((column) => column.name.trim() !== '') &&
    ofAnother.length === 0

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (!canReview || !preview.data) {
      return
    }

    setRequest({
      id: id.trim(),
      connectionId: connection,
      // The directory as the source is to keep it: the one that was looked into, or that one written with a variable.
      directory: writtenDirectory.trim() === '' ? directory : writtenDirectory.trim(),
      description: commentToSend(description),
      files: {
        pattern: pattern.trim(),
        delimiter: preview.data.delimiter,
        quote: reading.quote,
        hasHeader: reading.hasHeader,
        columns: included.map((column) => ({
          name: column.name.trim(),
          dataKind: column.dataKind,
          isNullable: column.isNullable,
          ...(reading.hasHeader ? { header: column.column.header } : { position: column.column.position }),
        })),
        ...(archive.trim() === '' ? {} : { archive: archive.trim() }),
        ...(rejected.trim() === '' ? {} : { rejected: rejected.trim() }),
      },
    })
  }

  const delimiters = ['', ...Object.keys(delimiterLabels)]
  const quotes: [string, string][] = [
    ['"', 'Double quote'],
    ["'", 'Single quote'],
    ['', 'None'],
  ]
  const shownId = id.trim() === '' ? 'ID' : id.trim()
  const ways = waysFrom(directory, contents.data?.directories ?? [])

  return (
    <>
    <Dialog title="New source of files" onClose={onClose} wide wider>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <p className="muted">
            A source of files is one feed: the files of one directory that a pattern takes, such as each
            day&rsquo;s orders, read one way into one table. Another kind of file in the same directory is a source
            of its own.
          </p>

          {connections.isPending ? (
            <Loading label="Loading the connections…" />
          ) : connections.isError ? (
            isNotSetUp(connections.error) ? (
              <div className="note" role="status">
                <p>
                  Files are recorded in tables the database does not have yet. Setting it up again on the
                  Administration page creates them.
                </p>
              </div>
            ) : (
              <ErrorNote error={connections.error} onRetry={() => connections.refetch()} />
            )
          ) : connections.data.length === 0 ? (
            <div className="note" role="status">
              <p>
                No directory is connected to yet. An administrator makes a connection to the directory the files
                arrive in, under Connections, and a source of its files is then made here.
              </p>
            </div>
          ) : (
            <>
              <div className="field-row even">
                <div className="field">
                  <label htmlFor={`${formId}-connection`}>Connection</label>
                  <select
                    id={`${formId}-connection`}
                    value={connection}
                    onChange={(event) => goTo(event.target.value, '')}
                  >
                    {connections.data.map((each) => (
                      <option key={each.id} value={each.id}>
                        {each.id} ({each.path})
                      </option>
                    ))}
                  </select>
                </div>
                <div className="field">
                  <label htmlFor={`${formId}-directory`}>Directory</label>
                  <select
                    id={`${formId}-directory`}
                    className={directory === '' ? undefined : 'mono'}
                    value={directory}
                    aria-describedby={`${formId}-directory-hint`}
                    onChange={(event) => goTo(connection, event.target.value)}
                  >
                    {ways.map((way) => (
                      <option key={way.path} value={way.path}>
                        {way.label}
                      </option>
                    ))}
                  </select>
                </div>
              </div>
              <p className="field-hint after-row" id={`${formId}-directory-hint`}>
                Where the files arrive. The directories on the way to it and those in it are offered, so choosing one
                goes there. Only the files in the directory itself are looked at, not those in directories under it.
              </p>

              {contents.isPending ? (
                <Loading label="Looking for files…" />
              ) : contents.isError ? (
                <ErrorNote error={contents.error} onRetry={() => contents.refetch()} />
              ) : file === '' ? (
                <div className="note" role="status">
                  <p>
                    {contents.data.files.length === 0
                      ? 'This directory holds no file.'
                      : 'Every file in this directory is read by a source already.'}
                    {contents.data.directories.length > 0 && ' Choose a directory in it to look there.'}
                  </p>
                </div>
              ) : (
                <>
                  <div className="field-row even">
                    <div className="field">
                      <label htmlFor={`${formId}-file`}>File to look at</label>
                      <select
                        id={`${formId}-file`}
                        className="mono"
                        value={file}
                        onChange={(event) => {
                          setChosenFile(event.target.value)
                          setTypedPattern(null)
                          setTypedId(null)
                        }}
                      >
                        {unread.map((name) => (
                          <option key={name} value={name}>
                            {name}
                          </option>
                        ))}
                      </select>
                    </div>
                    <div className="field">
                      <label htmlFor={`${formId}-pattern`}>Files of the source</label>
                      <input
                        id={`${formId}-pattern`}
                        type="text"
                        className="mono"
                        value={pattern}
                        autoComplete="off"
                        spellCheck={false}
                        aria-describedby={`${formId}-pattern-hint`}
                        onChange={(event) => setTypedPattern(event.target.value)}
                      />
                    </div>
                  </div>
                  <p className="field-hint after-row" id={`${formId}-pattern-hint`}>
                    The name of one file, or a pattern in which * stands for any characters and ? for any one, such as{' '}
                    <span className="mono">orders_*.csv</span>.{' '}
                    {taken.length === 0
                      ? 'It takes no file that is in the directory now.'
                      : `It takes ${counted(taken.length, 'file')} now: ${taken
                          .slice(0, 5)
                          .map((each) => each.name)
                          .join(', ')}${taken.length > 5 ? ', and more' : ''}.`}{' '}
                    Files that arrive later and that it takes are the source&rsquo;s too.
                  </p>
                  {ofAnother.length > 0 && (
                    <div className="note warning" role="alert">
                      <p>
                        <span className="mono">{ofAnother[0].name}</span> is read by source{' '}
                        <span className="mono">{ofAnother[0].sourceId}</span> already. A file is read by one source,
                        so the pattern has to leave it out.
                      </p>
                    </div>
                  )}

                  <div className="file-reading">
                    <div className="field">
                      <span className="field-label" id={`${formId}-delimiter`}>
                        Between the cells
                      </span>
                      <div className="choice" role="group" aria-labelledby={`${formId}-delimiter`}>
                        {delimiters.map((delimiter) => (
                          <button
                            key={delimiter}
                            type="button"
                            aria-pressed={reading.delimiter === delimiter}
                            onClick={() => setReading({ ...reading, delimiter })}
                          >
                            {delimiter === '' ? 'Find it' : delimiterLabels[delimiter]}
                          </button>
                        ))}
                      </div>
                    </div>
                    <div className="field">
                      <span className="field-label" id={`${formId}-quote`}>
                        Around a cell
                      </span>
                      <div className="choice" role="group" aria-labelledby={`${formId}-quote`}>
                        {quotes.map(([quote, label]) => (
                          <button
                            key={label}
                            type="button"
                            aria-pressed={reading.quote === quote}
                            onClick={() => setReading({ ...reading, quote })}
                          >
                            {label}
                          </button>
                        ))}
                      </div>
                    </div>
                    <div className="field">
                      <span className="field-label" id={`${formId}-header`}>
                        The first line
                      </span>
                      <div className="choice" role="group" aria-labelledby={`${formId}-header`}>
                        <button
                          type="button"
                          aria-pressed={reading.hasHeader}
                          onClick={() => setReading({ ...reading, hasHeader: true })}
                        >
                          Names the columns
                        </button>
                        <button
                          type="button"
                          aria-pressed={!reading.hasHeader}
                          onClick={() => setReading({ ...reading, hasHeader: false })}
                        >
                          Is a row
                        </button>
                      </div>
                    </div>
                  </div>

                  {preview.isPending ? (
                    <Loading label="Reading the file…" />
                  ) : preview.isError ? (
                    <ErrorNote error={preview.error} onRetry={() => preview.refetch()} />
                  ) : (
                    <>
                      {preview.data.problems.length > 0 && (
                        <div className="note warning" role="alert">
                          <p>
                            <strong>The file is not written as it was said to be.</strong> A load would refuse it.
                          </p>
                          <ul>
                            {preview.data.problems.map((problem) => (
                              <li key={problem}>{problem}</li>
                            ))}
                          </ul>
                        </div>
                      )}
                      <div className="panel">
                        <table className="grid plain" aria-label={`Columns of ${preview.data.name}`}>
                          <thead>
                            <tr>
                              <th scope="col">
                                <span className="visually-hidden">In the table</span>
                              </th>
                              <th scope="col">
                                <span className="th-label">{reading.hasHeader ? 'In the file' : 'Place'}</span>
                              </th>
                              <th scope="col">
                                <span className="th-label">Column</span>
                              </th>
                              <th scope="col">
                                <span className="th-label">Kind of value</span>
                              </th>
                              <th scope="col">
                                <span className="th-label">Allows null</span>
                              </th>
                              <th scope="col">
                                <span className="th-label">First values</span>
                              </th>
                            </tr>
                          </thead>
                          <tbody>
                            {columns.map((column) => {
                              const inFile = column.column.header ?? `Column ${column.column.position}`
                              return (
                                <tr key={column.key}>
                                  <td>
                                    <input
                                      type="checkbox"
                                      aria-label={`${inFile} is a column of the source`}
                                      checked={column.included}
                                      disabled={column.unnamed}
                                      title={
                                        column.unnamed
                                          ? 'The first line gives this column no name, so it cannot be found in a file'
                                          : undefined
                                      }
                                      onChange={(event) => choose(column.key, { included: event.target.checked })}
                                    />
                                  </td>
                                  <td className="wrap">{inFile}</td>
                                  <td>
                                    <input
                                      type="text"
                                      className="mono"
                                      aria-label={`Name of ${inFile} in the source`}
                                      value={column.name}
                                      disabled={!column.included}
                                      autoComplete="off"
                                      spellCheck={false}
                                      onChange={(event) => choose(column.key, { name: event.target.value })}
                                    />
                                  </td>
                                  <td>
                                    <select
                                      aria-label={`Kind of value of ${inFile}`}
                                      value={column.dataKind}
                                      disabled={!column.included}
                                      onChange={(event) => choose(column.key, { dataKind: event.target.value as DataKind })}
                                    >
                                      {dataKinds.map((kind) => (
                                        <option key={kind} value={kind}>
                                          {kind}
                                        </option>
                                      ))}
                                    </select>
                                  </td>
                                  <td>
                                    <input
                                      type="checkbox"
                                      aria-label={`${inFile} allows null`}
                                      checked={column.isNullable}
                                      disabled={!column.included}
                                      onChange={(event) => choose(column.key, { isNullable: event.target.checked })}
                                    />
                                  </td>
                                  <td className="wrap muted">{column.values.join(' · ')}</td>
                                </tr>
                              )
                            })}
                          </tbody>
                        </table>
                      </div>
                      <p className="field-hint">
                        The kind of each column is proposed from the first rows of{' '}
                        <span className="mono">{preview.data.name}</span>, and a later row can hold something else: a
                        load refuses a value that is not of its column&rsquo;s kind. A value is read in one way only: a
                        date as 2026-03-31, a date and time as 2026-03-31T13:45:00, a number with a point before its
                        decimals. After these columns the table has two of its own,{' '}
                        <span className="mono">_source_file</span> and <span className="mono">_loaded_at</span>.
                      </p>
                    </>
                  )}

                  <div className="field-row even">
                    <div className="field">
                      <label htmlFor={`${formId}-id`}>Source ID</label>
                      <input
                        id={`${formId}-id`}
                        type="text"
                        className="mono"
                        value={id}
                        autoComplete="off"
                        spellCheck={false}
                        aria-describedby={`${formId}-id-hint`}
                        onChange={(event) => setTypedId(event.target.value)}
                      />
                      <p className="field-hint" id={`${formId}-id-hint`}>
                        Transformations read its rows as{' '}
                        <span className="mono">
                          source_{shownId}.{shownId}
                        </span>
                        , so the ID cannot be changed later.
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
                        placeholder="What the files hold and what they are for."
                        value={description}
                        onChange={(event) => setDescription(event.target.value)}
                      />
                    </div>
                  </div>

                  <div className="field">
                    <label htmlFor={`${formId}-written`}>
                      <span>Directory, written with a variable</span>
                      <span className="field-kind">Optional</span>
                    </label>
                    <input
                      id={`${formId}-written`}
                      type="text"
                      className="mono"
                      value={writtenDirectory}
                      autoComplete="off"
                      spellCheck={false}
                      placeholder={directory === '' ? '{env:stage}' : `${directory.split('/').slice(0, -1).concat('{env:stage}').join('/')}`}
                      aria-describedby={`${formId}-written-hint`}
                      onChange={(event) => setWrittenDirectory(event.target.value)}
                    />
                    <p className="field-hint" id={`${formId}-written-hint`}>
                      Left empty, the source reads the directory chosen above. To have it follow an environment
                      variable, write the directory here with the variable in place of a part, as{' '}
                      <span className="mono">{'exports/{env:stage}'}</span>: the source then reads whichever directory
                      that is with the variable's value, now and when the value changes. It has to come to a directory
                      that is there now.
                    </p>
                  </div>

                  <div className="field-row even">
                    <div className="field">
                      <label htmlFor={`${formId}-archive`}>
                        <span>Archive folder</span>
                        <span className="field-kind">Optional</span>
                      </label>
                      <input
                        id={`${formId}-archive`}
                        type="text"
                        className="mono"
                        value={archive}
                        autoComplete="off"
                        spellCheck={false}
                        placeholder={directory === '' ? 'archive' : `${directory}/archive`}
                        aria-describedby={`${formId}-folders-hint`}
                        onChange={(event) => setArchive(event.target.value)}
                      />
                    </div>
                    <div className="field">
                      <label htmlFor={`${formId}-rejected`}>
                        <span>Rejected folder</span>
                        <span className="field-kind">Optional</span>
                      </label>
                      <input
                        id={`${formId}-rejected`}
                        type="text"
                        className="mono"
                        value={rejected}
                        autoComplete="off"
                        spellCheck={false}
                        placeholder={directory === '' ? 'rejected' : `${directory}/rejected`}
                        aria-describedby={`${formId}-folders-hint`}
                        onChange={(event) => setRejected(event.target.value)}
                      />
                    </div>
                  </div>
                  <p className="field-hint" id={`${formId}-folders-hint`}>
                    Where a file is moved once a load has copied it, and where one is moved that a load rejected, with a
                    note of what is wrong with it: each a
                    directory under the connection's that is there already, written from the connection's directory,
                    where a part can be an environment variable too.
                    Left empty, files stay where they arrive. Both can be changed later.
                  </p>
                </>
              )}
            </>
          )}
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={!canReview}>
            Review
          </button>
        </footer>
      </form>
    </Dialog>

      {request && (
        <ConfirmChangeDialog
          title={`Make source ${request.id}`}
          confirmLabel="Make source"
          preview={() => previewCreateFileSource(request)}
          apply={() => createFileSource(request)}
          onClose={() => setRequest(null)}
          onDone={() => {
            setRequest(null)
            // A source of this ID that was read before it was dropped is not this one.
            void queryClient.resetQueries({ queryKey: dataSourceKeys.source(request.id) })
            void queryClient.invalidateQueries({ queryKey: dataSourceKeys.all, exact: true })
            void queryClient.invalidateQueries({ queryKey: directoryKeys.connection(request.connectionId) })
            onCreated(request.id)
          }}
        >
          <p>
            The source is recorded, with a table for the rows of the files{' '}
            <span className="mono">{request.files.pattern}</span> and a view named{' '}
            <span className="mono">
              source_{request.id}.{request.id}
            </span>{' '}
            over it. No rows are copied yet: the source is loaded from its own page.{' '}
            {request.files.archive === undefined && request.files.rejected === undefined
              ? 'The files are left as they are.'
              : 'No file is moved until a load has dealt with it.'}
          </p>
        </ConfirmChangeDialog>
      )}
    </>
  )
}
