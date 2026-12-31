import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router'
import { ApiError } from '../../api/client'
import { dataSourceKeys, directoryText, listDataSources } from '../../api/dataSources'
import {
  directoryKeys,
  getDirectoryConnection,
  getDirectoryConnectionState,
  type DirectoryConnection,
} from '../../api/directories'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { PlusIcon } from '../../components/icons'
import { counted } from './files'
import { NewFileSourceDialog } from './NewFileSourceDialog'

/** The connection to a directory that the address names. Opening another starts this view afresh. */
export function DirectoryConnectionDetail() {
  const { connectionId = '' } = useParams()
  return <Detail key={connectionId} id={connectionId} />
}

function Detail({ id }: { id: string }) {
  const connection = useQuery({ queryKey: directoryKeys.definition(id), queryFn: () => getDirectoryConnection(id) })

  if (connection.isPending) {
    return <Loading label="Loading the connection…" />
  }

  if (connection.isError) {
    return connection.error instanceof ApiError && connection.error.status === 404 ? (
      <EmptyState title="There is no such connection">
        No connection to a directory is called <strong className="mono">{id}</strong>. It may have been deleted. Pick
        another on the left.
      </EmptyState>
    ) : (
      <div className="pad">
        <ErrorNote error={connection.error} onRetry={() => connection.refetch()} />
      </div>
    )
  }

  return <Loaded connection={connection.data} />
}

/**
 * A connection to a directory as someone who makes sources needs it: which directory it goes
 * to, whether the host can read it, and the sources that read files of it, with the way to
 * make another. It is not changed or deleted from here: a connection is managed under
 * Connections, at the top of the list.
 */
function Loaded({ connection }: { connection: DirectoryConnection }) {
  const navigate = useNavigate()
  const [addingSource, setAddingSource] = useState(false)

  const allSources = useQuery({ queryKey: dataSourceKeys.all, queryFn: listDataSources })
  const sources = (allSources.data ?? []).filter(
    (source) => source.type === 'Directory' && source.connectionId === connection.id,
  )

  // Whether the directory can be read is looked at afresh each time the connection is opened.
  const state = useQuery({
    queryKey: directoryKeys.state(connection.id),
    queryFn: () => getDirectoryConnectionState(connection.id),
    staleTime: 0,
  })

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <h2 className="mono">{connection.id}</h2>
          <p className="muted">
            Directory · <span className="mono">{connection.path}</span>
          </p>
        </div>
      </header>

      <div className="detail-body">
        <div className="panel connection-card">
          <header className="connection-card-header">
            <h3>Directory</h3>
            {state.isPending ? (
              <span className="badge">Checking…</span>
            ) : state.data?.reached ? (
              <span className="badge ok">Readable</span>
            ) : (
              <span className="badge danger">Not readable</span>
            )}
          </header>

          <dl className="values">
            <div>
              <dt>Path</dt>
              <dd className="mono">{connection.path}</dd>
            </div>
            <div>
              <dt>Holds</dt>
              <dd>
                {state.data?.reached ? (
                  `${counted(state.data.directories.length, 'directory', 'directories')} and ${counted(state.data.files, 'file')}`
                ) : (
                  <span className="null">{state.isPending ? 'Checking…' : 'Unknown'}</span>
                )}
              </dd>
            </div>
          </dl>

          {state.isError && <ErrorNote error={state.error} onRetry={() => state.refetch()} />}
          {state.data && !state.data.reached && (
            <div className="note error" role="alert">
              <p>The directory was not read. {state.data.error}</p>
              <button type="button" className="button small" onClick={() => state.refetch()}>
                Try again
              </button>
            </div>
          )}
        </div>

        <div className="panel connection-card">
          <header className="connection-card-header">
            <h3>Sources that read its files</h3>
            <button type="button" className="button small for-change" onClick={() => setAddingSource(true)}>
              <PlusIcon />
              New source of files
            </button>
          </header>
          {allSources.isPending ? (
            <Loading label="Looking for its sources…" />
          ) : sources.length === 0 ? (
            <p className="muted">No source reads files of this directory yet.</p>
          ) : (
            <ul className="database-list">
              {sources.map((source) => (
                <li key={source.id}>
                  <Link className="mono" to={`/data-sources/sources/${encodeURIComponent(source.id)}`}>
                    {source.id}
                  </Link>
                  <span className="muted">
                    in <span className={source.directory === '' ? undefined : 'mono'}>{directoryText(source.directory)}</span>
                  </span>
                </li>
              ))}
            </ul>
          )}
          <p className="muted">
            A source of files is one feed: the files of one directory that a pattern takes, read into one table. This
            directory, and each directory in it, can be read by as many sources as it holds kinds of file. Only the
            files in a directory itself are looked at, not those in directories under it.
          </p>
        </div>
      </div>

      {addingSource && (
        <NewFileSourceDialog
          connectionId={connection.id}
          onClose={() => setAddingSource(false)}
          onCreated={(id) => {
            setAddingSource(false)
            navigate(`/data-sources/sources/${encodeURIComponent(id)}`)
          }}
        />
      )}
    </div>
  )
}
