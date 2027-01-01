import { useMutation, useQueryClient, type UseQueryResult } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { dataSourceKeys } from '../../api/dataSources'
import {
  checkSourceFiles,
  delimiterText,
  directoryKeys,
  previewSetSourceFolders,
  setSourceFolders,
  startSourceLoad,
  type DatasetFile,
  type DatasetFileState,
  type DatasetFiles,
  type DatasetLoad,
  type DatasetLoadType,
  type FileCheck,
  type FileSourceFolders,
} from '../../api/directories'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { Dialog } from '../../components/Dialog'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { Section } from '../../components/Section'
import { counted, formatMoment, sizeText } from './files'

// What only a source of files has on its page: when it was last copied, its files, its loads,
// how its files are read, and the dialog that loads it.

const stateBadges: Record<DatasetFileState, string> = {
  New: 'badge',
  Loaded: 'badge ok',
  Changed: 'badge warn',
  Gone: 'badge',
  Arriving: 'badge',
}

const count = (files: DatasetFile[], state: DatasetFileState) => files.filter((file) => file.state === state).length

/** What the next incremental load would copy, in a sentence. */
function nextLoadText(files: DatasetFile[]): string {
  const added = count(files, 'New')
  const changed = count(files, 'Changed')
  const arriving = count(files, 'Arriving')
  const left =
    arriving === 0
      ? ''
      : ` ${counted(arriving, 'file')} ${arriving === 1 ? 'was' : 'were'} written in the last minute and ${arriving === 1 ? 'is' : 'are'} left for the load after.`
  if (added === 0 && changed === 0) {
    return `An incremental load would copy nothing: no file is new, and none has changed since it was copied.${left}`
  }

  const parts = [
    added > 0 ? `${counted(added, 'new file')}` : null,
    changed > 0 ? `${counted(changed, 'changed file')}` : null,
  ].filter((part) => part !== null)
  return `The next incremental load copies ${parts.join(' and ')}.${left}`
}

/**
 * How fresh a source of files is, in a few words for the top of its page: that its rows are
 * a copy, as of when, and of how many files, or that nothing has been copied yet.
 */
export function Freshness({ files, loads }: { files: DatasetFiles | undefined; loads: DatasetLoad[] | undefined }) {
  if (!files || !loads) {
    return <span className="muted">Checking when it was last loaded…</span>
  }

  const copied = files.files.filter((file) => file.load !== null)
  // A load that rejected a file copied the others, so the source is as of that load too.
  const latest = loads.find((load) => load.status !== 'Failed')
  const failed = loads.length > 0 && loads[0].status === 'Failed'
  const rejected = loads.length > 0 && loads[0].status === 'Incomplete' ? loads[0].rejected.length : 0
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
      {rejected > 0 && (
        <>
          {' '}
          <span className="badge warn">The latest load rejected {counted(rejected, 'file')}</span>
        </>
      )}
    </>
  )
}

interface DatasetFilesTabProps {
  sourceId: string
  files: UseQueryResult<DatasetFiles>
  loads: UseQueryResult<DatasetLoad[]>
}

/** What a check found of a file, in a few words: that nothing is wrong with it, or how much is. */
function CheckOutcome({ check }: { check: FileCheck }) {
  return check.problemCount === 0 ? (
    <>
      <span className="badge ok">No problems</span> <span className="muted">{counted(check.rows, 'row')}</span>
    </>
  ) : (
    <span className="badge danger">{counted(check.problemCount, 'problem')}</span>
  )
}

/**
 * The Files view of a source of files: its files, each with what it is to the source, and under them its loads.
 * The files the next load would copy can be checked first: each is read whole, and everything that is wrong
 * with it is listed under the files, where a load stops at the first thing.
 */
export function DatasetFilesTab({ sourceId, files, loads }: DatasetFilesTabProps) {
  const check = useMutation({ mutationFn: () => checkSourceFiles(sourceId) })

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
  const toCopy = count(listed, 'New') + count(listed, 'Changed')

  // A check is of a file as it was then: one that has been written since, or copied since, is shown as not checked.
  const checked = new Map(
    (check.data ?? [])
      .filter((each) =>
        listed.some(
          (file) =>
            file.name === each.name &&
            file.state === each.state &&
            file.size === each.size &&
            file.modifiedAt === each.modifiedAt,
        ),
      )
      .map((each) => [each.name, each]),
  )
  const broken = [...checked.values()].filter((each) => each.problemCount > 0)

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

      <Section
        title="Files"
        actions={
          files.data.error === null &&
          toCopy > 0 && (
            <button
              type="button"
              className="button small for-change"
              onClick={() => check.mutate()}
              disabled={check.isPending}
              title="Reads each new and changed file whole, as a load would, and lists everything that is wrong with it. Nothing is loaded."
            >
              {check.isPending ? 'Checking…' : 'Check files'}
            </button>
          )
        }
      >
        {listed.length === 0 ? (
          <EmptyState title="No files yet">
            The directory holds no file that <span className="mono">{files.data.pattern}</span> takes. One that
            arrives is copied by the next load.
          </EmptyState>
        ) : (
          <>
            {files.data.error === null && <p className="muted detail-note">{nextLoadText(listed)}</p>}
            {check.isError && <ErrorNote error={check.error} onRetry={() => check.mutate()} />}
            {check.isSuccess && checked.size > 0 && (
              <div className={broken.length === 0 ? 'note' : 'note warning'} role="status">
                <p>
                  {broken.length === 0
                    ? `Checked ${counted(checked.size, 'file')}, and nothing is wrong with ${checked.size === 1 ? 'it' : 'them'}: a load would copy ${counted(
                        [...checked.values()].reduce((rows, each) => rows + each.rows, 0),
                        'row',
                      )}.`
                    : `Checked ${counted(checked.size, 'file')}, and ${counted(broken.length, 'file')} ${broken.length === 1 ? 'has' : 'have'} problems, listed under the files. A load would reject ${broken.length === 1 ? 'it' : 'them'}${
                        checked.size === broken.length
                          ? ''
                          : ` and copy the ${checked.size - broken.length === 1 ? 'other' : 'others'}`
                      }.`}
                </p>
              </div>
            )}
            <div className="panel">
              <table className="grid plain" aria-label="Files of the source">
                <thead>
                  <tr>
                    <th scope="col">
                      <span className="th-label">File</span>
                    </th>
                    <th scope="col">
                      <span className="th-label">State</span>
                    </th>
                    {checked.size > 0 && (
                      <th scope="col">
                        <span className="th-label">Check</span>
                      </th>
                    )}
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
                      <td className="mono wrap">
                        {file.name}
                        {file.archivedAs !== null && <div className="muted">now {file.archivedAs}</div>}
                      </td>
                      <td>
                        <span className={stateBadges[file.state]}>{file.state}</span>
                        {file.rejection !== null && (
                          <>
                            {' '}
                            <span className="badge danger" title={file.rejection.reason}>
                              Rejected by load {file.rejection.load}
                            </span>
                          </>
                        )}
                      </td>
                      {checked.size > 0 && (
                        <td>{checked.has(file.name) && <CheckOutcome check={checked.get(file.name)!} />}</td>
                      )}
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
            {broken.map((each) => (
              <div key={each.name}>
                <p className="detail-note">
                  <span className="mono">{each.name}</span> · {counted(each.problemCount, 'problem')}
                </p>
                <div className="panel">
                  <table className="grid plain" aria-label={`Problems of ${each.name}`}>
                    <thead>
                      <tr>
                        <th scope="col" className="num">
                          <span className="th-label">Line</span>
                        </th>
                        <th scope="col">
                          <span className="th-label">Problem</span>
                        </th>
                      </tr>
                    </thead>
                    <tbody>
                      {each.problems.map((problem, at) => (
                        <tr key={at}>
                          <td className="num">{problem.line ?? ''}</td>
                          <td className="wrap">{problem.message}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
                {each.problemCount > each.problems.length && (
                  <p className="muted detail-note">
                    And {counted(each.problemCount - each.problems.length, 'more problem')} after these.
                  </p>
                )}
              </div>
            ))}
            {listed
              .filter((file) => file.rejection !== null)
              .map((file) => (
                <p key={file.name} className="detail-note">
                  <span className="mono">{file.name}</span> was rejected by load {file.rejection!.load}.{' '}
                  {file.rejection!.reason}
                </p>
              ))}
            <p className="muted detail-note">
              A file is new until a load has copied it, and changed when it has another size or was written at
              another time than when it was copied. One that is gone from the directory keeps its rows in the
              source until a reload. A file that a load rejected was not copied, and the source holds of it what it
              held before: the next load tries it again, so it is put right first.
              {(files.data.archive !== null || files.data.rejected !== null) &&
                ` Once a load is kept, ${[
                  files.data.archive === null ? null : `a file it copied is moved to ${files.data.archive}`,
                  files.data.rejected === null
                    ? null
                    : `a file it rejected for what it holds is moved to ${files.data.rejected}, with a note beside it of what is wrong with it`,
                ]
                  .filter((part) => part !== null)
                  .join(' and ')}, under its own name with what became of it and when. A file that was written in the last minute is left for the next load.`}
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
          <p className="muted">The source has not been loaded yet. Load… at the top of the page copies its files.</p>
        ) : (
          <div className="panel">
            <table className="grid plain" aria-label="Loads of the source">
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
                      <span className={loadBadges[load.status]}>{load.status}</span>
                    </td>
                    <td>
                      <time dateTime={load.startedAt} title={load.startedAt}>
                        {formatMoment(load.startedAt)}
                      </time>
                    </td>
                    <td className="wrap">
                      {load.status === 'Failed' ? load.error : loadText(load)}
                      {load.status !== 'Failed' && load.error !== null && <div>{load.error}</div>}
                      {load.rejected.map((file) => (
                        <div key={file.name}>
                          <span className="mono">{file.name}</span>: {file.reason}
                        </div>
                      ))}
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

const loadBadges: Record<DatasetLoad['status'], string> = {
  Succeeded: 'badge ok',
  Incomplete: 'badge warn',
  Failed: 'badge danger',
}

/** What a load that did not fail did, in a sentence or two: what it copied, and how many files it rejected. */
function loadText(load: DatasetLoad): string {
  const rejected = load.rejected.length === 0 ? '' : ` Rejected ${counted(load.rejected.length, 'file')}.`
  if (load.filesLoaded === 0 && load.rowsRemoved === 0) {
    return load.rejected.length === 0 ? 'Found nothing to copy.' : `Copied nothing.${rejected}`
  }

  const copied = `Copied ${counted(load.filesLoaded, 'file')}, which added ${counted(load.rowsAdded, 'row')}`
  const removed =
    load.rowsRemoved === 0
      ? ''
      : load.type === 'Reload'
        ? `, in place of the ${counted(load.rowsRemoved, 'row')} the source held`
        : `, in place of ${counted(load.rowsRemoved, 'row')} of the files that had changed`
  return `${copied}${removed}.${rejected}`
}

/** How the files of a source are read, under its columns: which files, written how, and where each column is found. */
/** What a path comes to now, said after the path as it is written, where it names an environment variable. */
function Now({ written, now }: { written: string; now: string | null }) {
  return now === null || now === written ? null : (
    <>
      {' '}
      <span className="muted">
        now <span className="mono">{now}</span>
      </span>
    </>
  )
}

interface HowFilesAreReadProps {
  sourceId: string
  /** The directory the files arrive in, as the source has it written, from its connection's directory. */
  directory: string
  files: UseQueryResult<DatasetFiles>
}

export function HowFilesAreRead({ sourceId, directory, files }: HowFilesAreReadProps) {
  const [changingFolders, setChangingFolders] = useState(false)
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
              <dt>Arrive in</dt>
              <dd>
                {directory === '' ? 'The directory of the connection' : <span className="mono">{directory}</span>}
                <Now written={directory} now={files.data.directoryNow} />
              </dd>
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
            <div>
              <dt>A copied file</dt>
              <dd>
                {files.data.archive === null ? (
                  'Stays where it arrived'
                ) : (
                  <>
                    Is moved to <span className="mono">{files.data.archive}</span>
                    <Now written={files.data.archive} now={files.data.archiveNow} />
                  </>
                )}
              </dd>
            </div>
            <div>
              <dt>A rejected file</dt>
              <dd>
                {files.data.rejected === null ? (
                  'Stays where it arrived'
                ) : (
                  <>
                    Is moved to <span className="mono">{files.data.rejected}</span>
                    <Now written={files.data.rejected} now={files.data.rejectedNow} />
                  </>
                )}
              </dd>
            </div>
          </dl>
          <p>
            <button type="button" className="button small for-change" onClick={() => setChangingFolders(true)}>
              Change folders…
            </button>
          </p>
          {changingFolders && (
            <FoldersDialog
              sourceId={sourceId}
              folders={{ archive: files.data.archive, rejected: files.data.rejected }}
              onClose={() => setChangingFolders(false)}
            />
          )}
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
            A file has no constraints or indexes. Which files a source reads and how cannot be changed: the source
            is deleted and made again. Where its files go afterwards can be.
          </p>
        </>
      )}
    </Section>
  )
}

interface FoldersDialogProps {
  sourceId: string
  /** The folders the source has now. */
  folders: FileSourceFolders
  onClose: () => void
}

/**
 * Asks where the files of a source go once a load has dealt with them, shows what the change
 * would do, and makes it. A folder that is left empty is none: such files stay where they arrive.
 */
function FoldersDialog({ sourceId, folders, onClose }: FoldersDialogProps) {
  const queryClient = useQueryClient()
  const formId = useId()
  const [archive, setArchive] = useState(folders.archive ?? '')
  const [rejected, setRejected] = useState(folders.rejected ?? '')
  const [request, setRequest] = useState<FileSourceFolders | null>(null)

  const submit = (event: FormEvent) => {
    event.preventDefault()
    setRequest({
      archive: archive.trim() === '' ? null : archive.trim(),
      rejected: rejected.trim() === '' ? null : rejected.trim(),
    })
  }

  return (
    <>
      <Dialog title={`Folders of ${sourceId}`} onClose={onClose}>
        <form className="dialog-form" onSubmit={submit} noValidate>
          <div className="dialog-body">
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
                placeholder="exports/archive"
                onChange={(event) => setArchive(event.target.value)}
              />
              <p className="field-hint">
                Where a file is moved once a load has copied it. Its rows still name it as it arrived, and a reload
                reads it there.
              </p>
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
                placeholder="exports/rejected"
                onChange={(event) => setRejected(event.target.value)}
              />
              <p className="field-hint">
                Where a file is moved when a load rejected it for what it holds, with a note beside it that says
                everything that is wrong with it, by line.
              </p>
            </div>
            <p className="muted">
              Each is a directory under the connection's that is there already, written from the connection's
              directory, where a part can be an environment variable, as{' '}
              <span className="mono">{'archive/{env:stage}'}</span>. It is not the directory the files arrive in, and
              no source reads it. Left empty, files stay
              where they arrive. A file is moved under its own name with what became of it and when before its
              extension, such as <span className="mono">orders_01.archived.20270102-060012.csv</span>, so no file is
              ever written over.
            </p>
          </div>
          <footer className="dialog-footer">
            <button type="button" className="button" onClick={onClose}>
              Cancel
            </button>
            <button type="submit" className="button primary">
              Review
            </button>
          </footer>
        </form>
      </Dialog>

      {request && (
        <ConfirmChangeDialog
          title={`Change the folders of ${sourceId}`}
          confirmLabel="Change folders"
          preview={() => previewSetSourceFolders(sourceId, request)}
          apply={() => setSourceFolders(sourceId, request)}
          onClose={() => setRequest(null)}
          onDone={() => {
            setRequest(null)
            void queryClient.invalidateQueries({ queryKey: directoryKeys.sourceFiles(sourceId) })
            onClose()
          }}
        >
          <p>
            {request.archive === null ? (
              'A file that a load copies stays where it arrived.'
            ) : (
              <>
                A file that a load copies is moved to <span className="mono">{request.archive}</span>, and so are the
                files earlier loads copied that are still where they arrived, by the next load.
              </>
            )}{' '}
            {request.rejected === null ? (
              'A file that a load rejects stays where it arrived.'
            ) : (
              <>
                A file that a load rejects for what it holds is moved to <span className="mono">{request.rejected}</span>.
              </>
            )}{' '}
            No file is moved now, and files that were moved before stay where they are.
            {(request.archive !== null || request.rejected !== null) &&
              ' A file that was written in the last minute is then left for the next load, since it may still be being written.'}
          </p>
        </ConfirmChangeDialog>
      )}
    </>
  )
}

interface LoadDialogProps {
  sourceId: string
  /** The files of the source as they are now, when they are known, which say what a load would copy. */
  files: DatasetFiles | undefined
  onClose: () => void
}

/**
 * Asks which load a source of files is to have, and why, and runs it. The load is run while
 * the dialog waits, and what came of it is said in the dialog: a load that failed is no error
 * of the page, since it was run and recorded, and copied nothing.
 */
export function LoadDialog({ sourceId, files, onClose }: LoadDialogProps) {
  const queryClient = useQueryClient()
  const formId = useId()
  const [type, setType] = useState<DatasetLoadType>('Incremental')
  const [why, setWhy] = useState('')

  const load = useMutation({
    mutationFn: () => startSourceLoad(sourceId, type, why),
    onSettled: () => {
      // What the source holds, its files, and its loads have all moved, whatever came of it. Its table is
      // its one dataset, and has its ID.
      void queryClient.invalidateQueries({ queryKey: directoryKeys.sourceFiles(sourceId) })
      void queryClient.invalidateQueries({ queryKey: directoryKeys.sourceLoads(sourceId) })
      void queryClient.invalidateQueries({ queryKey: ['data-sources', sourceId, 'dataset-rows', sourceId] })
      void queryClient.invalidateQueries({ queryKey: dataSourceKeys.dataset(sourceId, sourceId), exact: true })
    },
  })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    load.mutate()
  }

  const listed = files?.files ?? []
  const present = listed.filter((file) => file.state !== 'Gone').length

  return (
    <Dialog title={`Load ${sourceId}`} onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          {load.data ? (
            load.data.status === 'Succeeded' ? (
              <div className="note" role="status">
                <p>
                  <strong>Load {load.data.number} succeeded.</strong> {loadText(load.data)}
                </p>
                {load.data.error !== null && <p>{load.data.error}</p>}
              </div>
            ) : load.data.status === 'Incomplete' ? (
              <div className="note warning" role="alert">
                <p>
                  <strong>Load {load.data.number} is incomplete.</strong> {loadText(load.data)}
                </p>
                {load.data.rejected.map((file) => (
                  <p key={file.name}>
                    <span className="mono">{file.name}</span>: {file.reason}
                  </p>
                ))}
                {load.data.error !== null && <p>{load.data.error}</p>}
                <p>
                  A rejected file was not copied, and the source holds of it what it held before.{' '}
                  {files?.rejected == null
                    ? 'The next load tries it again once it is put right.'
                    : `One that was rejected for what it holds is now in ${files.rejected}, with a note beside it of everything that is wrong with it: put right and back where files arrive, it is copied by the next load.`}
                </p>
              </div>
            ) : (
              <div className="note error" role="alert">
                <p>
                  <strong>Load {load.data.number} failed, and copied nothing.</strong> The source holds what it held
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
                    : `Every file that is in the directory now, in place of everything the source holds, so that it holds what the directory holds and nothing else.${files ? ` That is ${counted(present, 'file')} now.` : ''}`}
                </p>
              </div>

              <div className="field">
                <label htmlFor={`${formId}-why`}>
                  <span>Why</span>
                  <span className="field-kind">Optional</span>
                </label>
                <textarea id={`${formId}-why`} rows={2} value={why} onChange={(event) => setWhy(event.target.value)} />
                <p className="field-hint">Kept with the load, in the list of the source's loads.</p>
              </div>

              <p className="muted">
                A file is copied whole or not at all. One that cannot be read, or holds a row that is refused, is
                rejected and changes nothing, and the other files are copied. The load names each rejected file, and
                says which line.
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
