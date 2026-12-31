import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { Link } from 'react-router'
import { isNotSetUp } from '../../api/client'
import { dataSourceKeys, listDataSources, type DataSourceSummary } from '../../api/dataSources'
import {
  changeDirectoryConnection,
  createDirectoryConnection,
  directoryKeys,
  dropDirectoryConnection,
  getAllowedDirectories,
  getDirectoryConnectionState,
  listDirectoryConnections,
  previewChangeDirectoryConnection,
  previewCreateDirectoryConnection,
  previewDropDirectoryConnection,
  testDirectoryConnection,
  type DirectoryConnection,
} from '../../api/directories'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { PencilIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { counted } from './files'

/**
 * The connections to directories: which directory of the host each goes to, whether it can be
 * read, and the sources that read files of it, with the ways to make one, to change one,
 * and to delete one. Making a connection is what lets a directory be read, so this list is the
 * list of the directories that are read. Above it stands what no connection can go to: the
 * host's own folders, and what is outside the limit of a deployment that sets one.
 *
 * A connection to a directory has no login and no password: the host reads the files itself.
 */
export function DirectoriesCard() {
  const queryClient = useQueryClient()
  const [creating, setCreating] = useState(false)
  const [changing, setChanging] = useState<DirectoryConnection | null>(null)
  const [dropping, setDropping] = useState<DirectoryConnection | null>(null)

  const connections = useQuery({
    queryKey: directoryKeys.all,
    queryFn: listDirectoryConnections,
    retry: (count, error) => !isNotSetUp(error) && count < 2,
  })
  const sources = useQuery({ queryKey: dataSourceKeys.all, queryFn: listDataSources })
  const allowed = useQuery({ queryKey: directoryKeys.allowed, queryFn: getAllowedDirectories })

  return (
    <div className="connections-part">
      <header className="connections-head">
        <h3>Directories</h3>
        <button
          type="button"
          className="button primary small for-administrator"
          disabled={!connections.isSuccess}
          onClick={() => setCreating(true)}
        >
          <PlusIcon />
          New directory
        </button>
      </header>

      <p className="muted">
        A directory is read once a connection is made to it here, and whether it can be read is shown beside it.
        The host's own folders are never read: the one it runs from, and those its secrets and keys are kept in.
        {allowed.data?.limited && (
          <>
            {' '}
            This deployment limits connections to{' '}
            {allowed.data.directories.map((directory, index) => (
              <span key={directory}>
                {index > 0 && ', '}
                <span className="mono">{directory}</span>
              </span>
            ))}{' '}
            and the directories under {allowed.data.directories.length === 1 ? 'it' : 'them'}, in the host's setting{' '}
            <span className="mono">{allowed.data.setting}</span>.
          </>
        )}
      </p>

      {connections.isPending ? (
        <Loading label="Loading the directories…" />
      ) : connections.isError ? (
        isNotSetUp(connections.error) ? (
          <div className="note" role="status">
            <p>
              Connections to directories are recorded in tables the database does not have yet. Setting it up
              again under <Link to="/administration/engine">Engine</Link> on the Administration page creates them,
              and changes nothing else.
            </p>
          </div>
        ) : (
          <ErrorNote error={connections.error} onRetry={() => connections.refetch()} />
        )
      ) : connections.data.length === 0 ? (
        <p className="muted">
          There is no connection to a directory yet. One is made once for a directory, however many sources
          later read files of it or of the directories under it.
        </p>
      ) : (
        <div className="panel">
          <table className="grid plain definition connections">
            <thead>
              <tr>
                <th scope="col">
                  <span className="th-label">Connection</span>
                </th>
                <th scope="col">
                  <span className="th-label">Directory</span>
                </th>
                <th scope="col">
                  <span className="th-label">Sources</span>
                </th>
                <th scope="col">
                  <span className="th-label">State</span>
                </th>
                <th scope="col" className="actions">
                  <span className="visually-hidden">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {connections.data.map((connection) => (
                <DirectoryRow
                  key={connection.id}
                  connection={connection}
                  sources={(sources.data ?? []).filter(
                    (source) => source.type === 'Directory' && source.connectionId === connection.id,
                  )}
                  sourcesAreKnown={sources.isSuccess}
                  onChange={() => setChanging(connection)}
                  onDrop={() => setDropping(connection)}
                />
              ))}
            </tbody>
          </table>
        </div>
      )}

      {creating && <DirectoryDialog onClose={() => setCreating(false)} />}

      {changing && <DirectoryDialog connection={changing} onClose={() => setChanging(null)} />}

      {dropping && (
        <ConfirmChangeDialog
          title={`Delete connection ${dropping.id}`}
          confirmLabel="Delete connection"
          danger
          preview={() => previewDropDirectoryConnection(dropping.id)}
          apply={() => dropDirectoryConnection(dropping.id)}
          onClose={() => setDropping(null)}
          onDone={() => {
            setDropping(null)
            void queryClient.invalidateQueries({ queryKey: directoryKeys.all, exact: true })
          }}
        >
          <p>
            This removes the record of the connection. No source reads files of it. The directory{' '}
            <span className="mono">{dropping.path}</span>, and every file in it, is left as it is.
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}

interface DirectoryRowProps {
  connection: DirectoryConnection
  /** The sources that read files of the connection's directory, or of one under it. */
  sources: DataSourceSummary[]
  /** Whether the sources have been read: until then a connection is not offered for deleting. */
  sourcesAreKnown: boolean
  onChange: () => void
  onDrop: () => void
}

/** One connection: where it goes, what is a directory of it, and whether its directory can be read, which is looked at afresh each time the list is opened. */
function DirectoryRow({ connection, sources, sourcesAreKnown, onChange, onDrop }: DirectoryRowProps) {
  const state = useQuery({
    queryKey: directoryKeys.state(connection.id),
    queryFn: () => getDirectoryConnectionState(connection.id),
    staleTime: 0,
  })
  const inUse = sources.length > 0
  const notRead = state.isError || (state.data !== undefined && !state.data.reached)

  return (
    <>
      <tr>
        <td>
          <Link className="mono" to={`/data-sources/directories/${encodeURIComponent(connection.id)}`}>
            {connection.id}
          </Link>
        </td>
        <td className="wrap">
          <span className="mono">{connection.path}</span>
        </td>
        <td>
          {!sourcesAreKnown ? (
            <span className="muted">Looking…</span>
          ) : !inUse ? (
            <span className="muted">None</span>
          ) : (
            sources.map((source, index) => (
              <span key={source.id}>
                {index > 0 && ', '}
                <Link className="mono" to={`/data-sources/sources/${encodeURIComponent(source.id)}`}>
                  {source.id}
                </Link>
              </span>
            ))
          )}
        </td>
        <td>
          {state.isPending ? (
            <span className="badge">Checking…</span>
          ) : notRead ? (
            <span className="badge danger">Not readable</span>
          ) : (
            <>
              <span className="badge ok">Readable</span>
              {state.data && (
                <div className="muted">
                  {counted(state.data.directories.length, 'directory', 'directories')}, {counted(state.data.files, 'file')}
                </div>
              )}
            </>
          )}
        </td>
        <td className="actions">
          <button
            type="button"
            className="icon-button for-administrator"
            aria-label={`Change connection ${connection.id}`}
            title="Change"
            onClick={onChange}
          >
            <PencilIcon />
          </button>
          <button
            type="button"
            className="icon-button danger for-administrator"
            aria-label={`Delete connection ${connection.id}`}
            title={inUse ? 'A connection can be deleted once its sources are deleted' : 'Delete'}
            disabled={!sourcesAreKnown || inUse}
            onClick={onDrop}
          >
            <TrashIcon />
          </button>
        </td>
      </tr>
      {notRead && (
        <tr className="row-note">
          <td colSpan={5}>
            {state.isError && <ErrorNote error={state.error} onRetry={() => state.refetch()} />}
            {state.data && !state.data.reached && (
              <div className="note error" role="alert">
                <p>The directory was not read. {state.data.error}</p>
                <button type="button" className="button small" onClick={() => state.refetch()}>
                  Try again
                </button>
              </div>
            )}
          </td>
        </tr>
      )}
    </>
  )
}

interface DirectoryDialogProps {
  /** The connection to change. Left out, a new one is made. */
  connection?: DirectoryConnection
  onClose: () => void
}

/**
 * Asks for the ID of a new connection and the directory it goes to, or for the directory an
 * existing one is to go to from now on. The directory can be looked into first. The change is
 * then shown as what it would do, and made when that is confirmed.
 */
function DirectoryDialog({ connection, onClose }: DirectoryDialogProps) {
  const queryClient = useQueryClient()
  const formId = useId()
  const [id, setId] = useState(connection?.id ?? '')
  const [path, setPath] = useState(connection?.path ?? '')

  // What was asked for and has yet to be confirmed. The form stays open under the
  // confirmation, so that a connection that cannot be made can be put right.
  const [request, setRequest] = useState<{ id: string; path: string } | null>(null)

  const trial = useMutation({ mutationFn: () => testDirectoryConnection(path.trim()) })
  const canReview = id.trim() !== '' && path.trim() !== '' && path.trim() !== connection?.path

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (canReview) {
      setRequest({ id: id.trim(), path: path.trim() })
    }
  }

  return (
    <>
      <Dialog title={connection ? `Change connection ${connection.id}` : 'New directory'} onClose={onClose}>
        <form className="dialog-form" onSubmit={submit} noValidate>
          <div className="dialog-body">
            {!connection && (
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
                  Lower-case letters, digits, and underscores, up to 52 characters. No connection to a server has
                  the same ID, and it cannot be changed later.
                </p>
              </div>
            )}

            <div className="field">
              <label htmlFor={`${formId}-path`}>Directory</label>
              <input
                id={`${formId}-path`}
                type="text"
                className="mono"
                value={path}
                autoFocus={connection !== undefined}
                autoComplete="off"
                spellCheck={false}
                aria-describedby={`${formId}-path-hint`}
                onChange={(event) => {
                  setPath(event.target.value)
                  trial.reset()
                }}
              />
              <p className="field-hint" id={`${formId}-path-hint`}>
                Where the directory is on the host, as a whole path, such as{' '}
                <span className="mono">/data/finance</span> or <span className="mono">D:\exports</span>. It can be any
                directory the account the host runs as can read, apart from the host's own folders. Nothing is made
                or changed in it.
                {connection && (
                  <> Every source on this connection then reads the directory of the same path under the new one.</>
                )}
              </p>
            </div>

            <div className="field">
              <button
                type="button"
                className="button small"
                disabled={path.trim() === '' || trial.isPending}
                onClick={() => trial.mutate()}
              >
                {trial.isPending ? 'Looking…' : 'Try'}
              </button>
              {trial.isError && <ErrorNote error={trial.error} />}
              {trial.data &&
                (trial.data.reached ? (
                  <div className="note" role="status">
                    <p>
                      The directory can be read. It holds{' '}
                      {counted(trial.data.directories.length, 'directory', 'directories')} and{' '}
                      {counted(trial.data.files, 'file')}.
                    </p>
                  </div>
                ) : (
                  <div className="note error" role="alert">
                    <p>The directory was not read. {trial.data.error}</p>
                  </div>
                ))}
            </div>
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
          title={connection ? `Change connection ${request.id}` : `Create connection ${request.id}`}
          confirmLabel={connection ? 'Change connection' : 'Create connection'}
          preview={() =>
            connection
              ? previewChangeDirectoryConnection(request.id, request.path)
              : previewCreateDirectoryConnection(request.id, request.path)
          }
          apply={() =>
            connection
              ? changeDirectoryConnection(request.id, request.path)
              : createDirectoryConnection(request.id, request.path)
          }
          onClose={() => setRequest(null)}
          onDone={() => {
            // A connection of this ID that was read before it was deleted is not this one.
            void queryClient.resetQueries({ queryKey: directoryKeys.connection(request.id) })
            void queryClient.invalidateQueries({ queryKey: directoryKeys.all, exact: true })
            // What the sources of a changed connection hold of files is asked for again.
            void queryClient.invalidateQueries({ queryKey: dataSourceKeys.all })
            onClose()
          }}
        >
          <p>
            The connection is recorded as going to <span className="mono">{request.path}</span>. The host reads the
            directory itself, so nothing is made in the database for it, and there is no login and no password.
            Whether the directory can be read is shown in the list of directories.
          </p>
        </ConfirmChangeDialog>
      )}
    </>
  )
}
