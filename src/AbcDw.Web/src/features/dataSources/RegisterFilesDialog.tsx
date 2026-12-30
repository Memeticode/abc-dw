import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { dataKinds, type DataKind } from '../../api/dataKinds'
import type { DataSource } from '../../api/dataSources'
import {
  delimiterLabels,
  directoryKeys,
  listSourceFiles,
  patternTakes,
  previewFile,
  type FilePreviewColumn,
  type FilePreviewRequest,
  type RegisterFileDatasetRequest,
} from '../../api/directories'
import { maxDescriptionLength } from '../../api/references'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { commentToSend } from '../referenceData/values'
import { counted, datasetIdOf } from './files'

interface RegisterFilesDialogProps {
  source: DataSource
  /** The files that were picked before the dialog was opened: one of them to look at, and the pattern that takes them. */
  picked?: { file: string; pattern: string }
  onClose: () => void
  /** Called with the dataset that was asked for, which is then shown as the change it would make. */
  onReview: (request: RegisterFileDatasetRequest) => void
}

/** What was said of a column of the file otherwise than it was proposed. */
interface ColumnChoice {
  included?: boolean
  name?: string
  dataKind?: DataKind
  isNullable?: boolean
}

/**
 * Asks which files of a source's directory are a dataset, how they are read, and which of
 * their columns the dataset has, each under which name and as which kind of value. One of the
 * files is read as it is said to be written, and shown, each time that is said otherwise, so
 * what is asked for is seen before it is asked.
 */
export function RegisterFilesDialog({ source, picked, onClose, onReview }: RegisterFilesDialogProps) {
  const formId = useId()
  const files = useQuery({ queryKey: directoryKeys.files(source.id), queryFn: () => listSourceFiles(source.id), staleTime: 0 })
  const unregistered = (files.data ?? []).filter((file) => file.datasetId === null).map((file) => file.name)

  // What was typed, or null where nothing was: what is proposed then follows the file that is looked at.
  const [chosenFile, setChosenFile] = useState<string | null>(picked?.file ?? null)
  const [typedPattern, setTypedPattern] = useState<string | null>(picked?.pattern ?? null)
  const [typedId, setTypedId] = useState<string | null>(null)
  const [description, setDescription] = useState('')
  const [reading, setReading] = useState<FilePreviewRequest>({ delimiter: '', quote: '"', hasHeader: true })
  const [choices, setChoices] = useState<Record<string, ColumnChoice>>({})

  const file = chosenFile ?? unregistered[0] ?? ''
  const pattern = typedPattern ?? file
  const id = typedId ?? datasetIdOf(pattern)

  const preview = useQuery({
    queryKey: directoryKeys.preview(source.id, file, reading),
    queryFn: () => previewFile(source.id, file, reading, 20),
    enabled: file !== '',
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

  const taken = (files.data ?? []).filter((each) => pattern.trim() !== '' && patternTakes(pattern.trim(), each.name))
  const ofAnother = taken.filter((each) => each.datasetId !== null)
  const included = columns.filter((column) => column.included)
  const canReview =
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

    onReview({
      id: id.trim(),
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
      description: commentToSend(description),
    })
  }

  const delimiters = ['', ...Object.keys(delimiterLabels)]
  const quotes: [string, string][] = [
    ['"', 'Double quote'],
    ["'", 'Single quote'],
    ['', 'None'],
  ]

  return (
    <Dialog title={`Register files of ${source.id}`} onClose={onClose} wide wider>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          {files.isPending ? (
            <Loading label="Looking for files…" />
          ) : files.isError ? (
            <ErrorNote error={files.error} onRetry={() => files.refetch()} />
          ) : file === '' ? (
            <div className="note" role="status">
              <p>
                There is no file to register: every file in the directory is a file of a dataset already, or the
                directory holds none.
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
                    onChange={(event) => setChosenFile(event.target.value)}
                  >
                    {(unregistered.includes(file) ? unregistered : [file, ...unregistered]).map((name) => (
                      <option key={name} value={name}>
                        {name}
                      </option>
                    ))}
                  </select>
                </div>
                <div className="field">
                  <label htmlFor={`${formId}-pattern`}>Files of the dataset</label>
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
                Files that arrive later and that it takes are the dataset's too.
              </p>
              {ofAnother.length > 0 && (
                <div className="note warning" role="alert">
                  <p>
                    <span className="mono">{ofAnother[0].name}</span> is a file of dataset{' '}
                    <span className="mono">{ofAnother[0].datasetId}</span> already. A file is a dataset's once, so
                    the pattern has to leave it out.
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
                    <button type="button" aria-pressed={reading.hasHeader} onClick={() => setReading({ ...reading, hasHeader: true })}>
                      Names the columns
                    </button>
                    <button type="button" aria-pressed={!reading.hasHeader} onClick={() => setReading({ ...reading, hasHeader: false })}>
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
                            <span className="visually-hidden">In the dataset</span>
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
                                  aria-label={`${inFile} is a column of the dataset`}
                                  checked={column.included}
                                  disabled={column.unnamed}
                                  title={column.unnamed ? 'The first line gives this column no name, so it cannot be found in a file' : undefined}
                                  onChange={(event) => choose(column.key, { included: event.target.checked })}
                                />
                              </td>
                              <td className="wrap">{inFile}</td>
                              <td>
                                <input
                                  type="text"
                                  className="mono"
                                  aria-label={`Name of ${inFile} in the dataset`}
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
                    The kind of each column is proposed from the first rows of <span className="mono">{preview.data.name}</span>,
                    and a later row can hold something else: a load refuses a value that is not of its column's kind.
                    A value is read in one way only: a date as 2026-03-31, a date and time as 2026-03-31T13:45:00, a
                    number with a point before its decimals. After these columns the dataset has two of its own,{' '}
                    <span className="mono">_source_file</span> and <span className="mono">_loaded_at</span>.
                  </p>
                </>
              )}

              <div className="field-row even">
                <div className="field">
                  <label htmlFor={`${formId}-id`}>Dataset ID</label>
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
                    Transformations read the dataset as{' '}
                    <span className="mono">
                      {source.schema}.{id.trim() === '' ? 'ID' : id.trim()}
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
                    placeholder="What the dataset holds and what it is for."
                    value={description}
                    onChange={(event) => setDescription(event.target.value)}
                  />
                </div>
              </div>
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
  )
}
