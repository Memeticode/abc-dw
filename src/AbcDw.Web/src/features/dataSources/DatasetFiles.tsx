import { useMutation, useQueryClient, type UseQueryResult } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { dataSourceKeys } from '../../api/dataSources'
import {
  delimiterText,
  directoryKeys,
  startDatasetLoad,
  type DatasetFile,
  type DatasetFileState,
  type DatasetFiles,
  type DatasetLoad,
  type DatasetLoadType,
} from '../../api/directories'
import { Dialog } from '../../components/Dialog'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { Section } from '../../components/Section'
import { counted, formatMoment, sizeText } from './files'

// What only a dataset of files has on its page: when it was last copied, its files, its loads,
// how its files are read, and the dialog that loads it.

const stateBadges: Record<DatasetFileState, string> = {
  New: 'badge',
  Loaded: 'badge ok',
  Changed: 'badge warn',
  Gone: 'badge',
}

const count = (files: DatasetFile[], state: DatasetFileState) => files.filter((file) => file.state === state).length

/** What the next incremental load would copy, in a sentence. */
function nextLoadText(files: DatasetFile[]): string {
  const added = count(files, 'New')
  const changed = count(files, 'Changed')
  if (added === 0 && changed === 0) {
    return 'An incremental load would copy nothing: no file is new, and none has changed since it was copied.'
  }

  const parts = [
    added > 0 ? `${counted(added, 'new file')}` : null,
    changed > 0 ? `${counted(changed, 'changed file')}` : null,
  ].filter((part) => part !== null)
  return `The next incremental load copies ${parts.join(' and ')}.`
}

/**
 * How fresh a dataset of files is, in a few words for the top of its page: that its rows are
 * a copy, as of when, and of how many files, or that nothing has been copied yet.
 */
export function Freshness({ files, loads }: { files: DatasetFiles | undefined; loads: DatasetLoad[] | undefined }) {
  if (!files || !loads) {
    return <span className="muted">Checking when it was last loaded…</span>
  }

  const copied = files.files.filter((file) => file.load !== null)
  const latest = loads.find((load) => load.status === 'Succeeded')
  const failed = loads.length > 0 && loads[0].status === 'Failed'
  return (
    <>
      {latest === undefined ? (
        <span className="badge">Not loaded yet</span>
      ) : (
        <>
          <span className="badge ok">Copied</span>{' '}
          <span>
            as of{' '}
            <time dateTime={latest.startedAt} title={latest.startedAt}>
              {formatMoment(latest.startedAt)}
            </time>{' '}
            · {counted(copied.length, 'file')} ·{' '}
            {counted(
              copied.reduce((rows, file) => rows + (file.rows ?? 0), 0),
              'row',
            )}
          </span>
        </>
      )}
      {failed && (
        <>
          {' '}
          <span className="badge danger">The latest load failed</span>
        </>
      )}
    </>
  )
}

interface DatasetFilesTabProps {
  files: UseQueryResult<DatasetFiles>
  loads: UseQueryResult<DatasetLoad[]>
}

/** The Files view of a dataset of files: its files, each with what it is to the dataset, and under them its loads. */
export function DatasetFilesTab({ files, loads }: DatasetFilesTabProps) {
  if (files.isPending) {
    return <Loading label="Looking for the files…" />
  }

  if (files.isError) {
    return (
      <div className="pad">
        <ErrorNote error={files.error} onRetry={() => files.refetch()} />
      </div>
    )
  }

  const listed = files.data.files
  return (
    <div className="detail-body">
      {files.data.error !== null && (
        <div className="note error" role="alert">
          <p>
            The directory was not read, so the files are shown as they were when they were copied. {files.data.error}
          </p>
          <button type="button" className="button small" onClick={() => files.refetch()}>
            Try again
          </button>
        </div>
      )}

      <Section title="Files">
        {listed.length === 0 ? (
          <EmptyState title="No files yet">
            The directory holds no file that <span className="mono">{files.data.pattern}</span> takes. One that
            arrives is copied by the next load.
          </EmptyState>
        ) : (
          <>
            {files.data.error === null && <p className="muted detail-note">{nextLoadText(listed)}</p>}
            <div className="panel">
              <table className="grid plain" aria-label="Files of the dataset">
                <thead>
                  <tr>
                    <th scope="col">
                      <span className="th-label">File</span>
                    </th>
                    <th scope="col">
                      <span className="th-label">State</span>
                    </th>
                    <th scope="col" className="num">
                      <span className="th-label">Size</span>
                    </th>
                    <th scope="col">
                      <span className="th-label">Last written</span>
                    </th>
                    <th scope="col" className="num">
                      <span className="th-label">Rows</span>
                    </th>
                    <th scope="col">
                      <span className="th-label">Loaded</span>
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {listed.map((file) => (
                    <tr key={file.name}>
                      <td className="mono">{file.name}</td>
                      <td>
                        <span className={stateBadges[file.state]}>{file.state}</span>
                      </td>
                      <td className="num">{sizeText(file.size)}</td>
                      <td>
                        <time dateTime={file.modifiedAt} title={file.modifiedAt}>
                          {formatMoment(file.modifiedAt)}
                        </time>
                      </td>
                      <td className="num">{file.rows === null ? '' : file.rows.toLocaleString()}</td>
                      <td>
                        {file.loadedAt === null ? (
                          <span className="muted">Not yet</span>
                        ) : (
                          <>
                            <time dateTime={file.loadedAt} title={file.loadedAt}>
                              {formatMoment(file.loadedAt)}
                            </time>
                            <span className="muted"> · load {file.load}</span>
                          </>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <p className="muted detail-note">
              A file is new until a load has copied it, and changed when it has another size or was written at
              another time than when it was copied. One that is gone from the directory keeps its rows in the
              dataset until a reload.
            </p>
          </>
        )}
      </Section>

      <Section title="Loads">
        {loads.isPending ? (
          <Loading label="Loading the loads…" />
        ) : loads.isError ? (
          <ErrorNote error={loads.error} onRetry={() => loads.refetch()} />
        ) : loads.data.length === 0 ? (
          <p className="muted">The dataset has not been loaded yet. Load… at the top of the page copies its files.</p>
        ) : (
          <div className="panel">
            <table className="grid plain" aria-label="Loads of the dataset">
              <thead>
                <tr>
                  <th scope="col" className="num">
                    <span className="th-label">Load</span>
                  </th>
                  <th scope="col">
                    <span className="th-label">Type</span>
                  </th>
                  <th scope="col">
                    <span className="th-label">Came to</span>
                  </th>
                  <th scope="col">
                    <span className="th-label">Started</span>
                  </th>
                  <th scope="col">
                    <span className="th-label">What it did</span>
                  </th>
                  <th scope="col">
                    <span className="th-label">By</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {loads.data.map((load) => (
                  <tr key={load.number}>
                    <td className="num">{load.number}</td>
                    <td>{load.type}</td>
                    <td>
                      <span className={load.status === 'Succeeded' ? 'badge ok' : 'badge danger'}>{load.status}</span>
                    </td>
                    <td>
                      <time dateTime={load.startedAt} title={load.startedAt}>
                        {formatMoment(load.startedAt)}
                      </time>
                    </td>
                    <td className="wrap">
                      {load.status === 'Failed' ? load.error : loadText(load)}
                      {load.comment !== null && <div className="muted">Why: {load.comment}</div>}
                    </td>
                    <td>{load.startedBy ?? <span className="muted">Unknown</span>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Section>
    </div>
  )
}

/** What a load that succeeded did, in a sentence. */
function loadText(load: DatasetLoad): string {
  if (load.filesLoaded === 0 && load.rowsRemoved === 0) {
    return 'Found nothing to copy.'
  }

  const copied = `Copied ${counted(load.filesLoaded, 'file')}, which added ${counted(load.rowsAdded, 'row')}`
  const removed =
    load.rowsRemoved === 0
      ? ''
      : load.type === 'Reload'
        ? `, in place of the ${counted(load.rowsRemoved, 'row')} the dataset held`
        : `, in place of ${counted(load.rowsRemoved, 'row')} of the files that had changed`
  return `${copied}${removed}.`
}

/** How the files of a dataset are read, under its columns: which files, written how, and where each column is found. */
export function HowFilesAreRead({ files }: { files: UseQueryResult<DatasetFiles> }) {
  return (
    <Section title="How the files are read">
      {files.isPending ? (
        <Loading label="Loading…" />
      ) : files.isError ? (
        <ErrorNote error={files.error} onRetry={() => files.refetch()} />
      ) : (
        <>
          <dl className="values">
            <div>
              <dt>Files</dt>
              <dd className="mono">{files.data.pattern}</dd>
            </div>
            <div>
              <dt>Between the cells</dt>
              <dd>A {delimiterText(files.data.delimiter)}</dd>
            </div>
            <div>
              <dt>Around a cell</dt>
              <dd>{files.data.quote === null ? 'Nothing' : <span className="mono">{files.data.quote}</span>}</dd>
            </div>
            <div>
              <dt>The first line</dt>
              <dd>{files.data.hasHeader ? 'Names the columns' : 'Is a row'}</dd>
            </div>
          </dl>
          <div className="panel">
            <table className="grid plain" aria-label="Where each column is found in a file">
              <thead>
                <tr>
                  <th scope="col">
                    <span className="th-label">Column</span>
                  </th>
                  <th scope="col">
                    <span className="th-label">{files.data.hasHeader ? 'In a file' : 'Place in a row'}</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {files.data.columns.map((column) => (
                  <tr key={column.name}>
                    <td className="mono">{column.name}</td>
                    <td>{files.data.hasHeader ? column.header : column.position}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <p className="muted detail-note">
            A file has no constraints or indexes. How the files of a dataset are read cannot be changed: the dataset
            is removed and registered again.
          </p>
        </>
      )}
    </Section>
  )
}

interface LoadDialogProps {
  sourceId: string
  datasetId: string
  /** The files of the dataset as they are now, when they are known, which say what a load would copy. */
  files: DatasetFiles | undefined
  onClose: () => void
}

/**
 * Asks which load a dataset of files is to have, and why, and runs it. The load is run while
 * the dialog waits, and what came of it is said in the dialog: a load that failed is no error
 * of the page, since it was run and recorded, and copied nothing.
 */
export function LoadDialog({ sourceId, datasetId, files, onClose }: LoadDialogProps) {
  const queryClient = useQueryClient()
  const formId = useId()
  const [type, setType] = useState<DatasetLoadType>('Incremental')
  const [why, setWhy] = useState('')

  const load = useMutation({
    mutationFn: () => startDatasetLoad(sourceId, datasetId, type, why),
    onSettled: () => {
      // What the dataset holds, its files, and its loads have all moved, whatever came of it.
      void queryClient.invalidateQueries({ queryKey: directoryKeys.datasetFiles(sourceId, datasetId) })
      void queryClient.invalidateQueries({ queryKey: directoryKeys.datasetLoads(sourceId, datasetId) })
      void queryClient.invalidateQueries({ queryKey: ['data-sources', sourceId, 'dataset-rows', datasetId] })
      void queryClient.invalidateQueries({ queryKey: dataSourceKeys.dataset(sourceId, datasetId), exact: true })
    },
  })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    load.mutate()
  }

  const listed = files?.files ?? []
  const present = listed.filter((file) => file.state !== 'Gone').length

  return (
    <Dialog title={`Load dataset ${datasetId}`} onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          {load.data ? (
            load.data.status === 'Succeeded' ? (
              <div className="note" role="status">
                <p>
                  <strong>Load {load.data.number} succeeded.</strong> {loadText(load.data)}
                </p>
              </div>
            ) : (
              <div className="note error" role="alert">
                <p>
                  <strong>Load {load.data.number} failed, and copied nothing.</strong> The dataset holds what it held
                  before.
                </p>
                <p>{load.data.error}</p>
              </div>
            )
          ) : (
            <>
              <div className="field">
                <span className="field-label" id={`${formId}-type`}>
                  What to copy
                </span>
                <div className="choice" role="group" aria-labelledby={`${formId}-type`}>
                  <button type="button" aria-pressed={type === 'Incremental'} onClick={() => setType('Incremental')}>
                    Incremental
                  </button>
                  <button type="button" aria-pressed={type === 'Reload'} onClick={() => setType('Reload')}>
                    Reload
                  </button>
                </div>
                <p className="field-hint">
                  {type === 'Incremental'
                    ? `The files that are new, and those that have changed since they were copied, whose rows are replaced. The rows of a file that is gone stay. ${files ? nextLoadText(listed) : ''}`
                    : `Every file that is in the directory now, in place of everything the dataset holds, so that it holds what the directory holds and nothing else.${files ? ` That is ${counted(present, 'file')} now.` : ''}`}
                </p>
              </div>

              <div className="field">
                <label htmlFor={`${formId}-why`}>
                  <span>Why</span>
                  <span className="field-kind">Optional</span>
                </label>
                <textarea id={`${formId}-why`} rows={2} value={why} onChange={(event) => setWhy(event.target.value)} />
                <p className="field-hint">Kept with the load, in the list of the dataset's loads.</p>
              </div>

              <p className="muted">
                A load is all or nothing: when one file cannot be read, or one row is refused, nothing is copied, and
                the load says which file and which line.
              </p>
              {load.isError && <ErrorNote error={load.error} />}
            </>
          )}
        </div>

        <footer className="dialog-footer">
          {load.data ? (
            <button type="button" className="button primary" onClick={onClose}>
              Done
            </button>
          ) : (
            <>
              <button type="button" className="button" onClick={onClose} disabled={load.isPending}>
                Cancel
              </button>
              <button type="submit" className="button primary" disabled={load.isPending}>
                {load.isPending ? 'Loading…' : 'Load'}
              </button>
            </>
          )}
        </footer>
      </form>
    </Dialog>
  )
}
