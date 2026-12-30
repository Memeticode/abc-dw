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
import { NewDataSourceDialog } from './NewDataSourceDialog'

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
 * A connection to a directory as someone who registers sources needs it: which directory it
 * goes to, whether the host can read it, and the directories in it, each of which can become
 * a source. It is not changed or deleted from here: a connection is managed under Connections,
 * at the top of the list.
 */
function Loaded({ connection }: { connection: DirectoryConnection }) {
  const navigate = useNavigate()

  // The directory a new source is being made for, or null when none is. Empty text is the connection's own.
  const [addingSource, setAddingSource] = useState<string | null>(null)

  const allSources = useQuery({ queryKey: dataSourceKeys.all, queryFn: listDataSources })
  const sources = (allSources.data ?? []).filter(
    (source) => source.type === 'Directory' && source.connectionId === connection.id,
  )
  const sourceOf = (directory: string) =>
    sources.find((source) => (source.directory ?? '').toLowerCase() === directory.toLowerCase())

  // Whether the directory can be read is looked at afresh each time the connection is opened.
  const state = useQuery({
    queryKey: directoryKeys.state(connection.id),
    queryFn: () => getDirectoryConnectionState(connection.id),
    staleTime: 0,
  })

  // The connection's own directory first, then those in it, then the directories of sources that are deeper or gone.
  const inIt = state.data?.reached ? state.data.directories : []
  const listed = new Set(['', ...inIt.map((directory) => directory.toLowerCase())])
  const directories = [
    '',
    ...inIt,
    ...sources.map((source) => source.directory ?? '').filter((directory) => !listed.has(directory.toLowerCase())),
  ]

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
            <h3>Directories that can be sources</h3>
          </header>
          <ul className="database-list">
            {directories.map((directory) => {
              const source = sourceOf(directory)
              return (
                <li key={directory}>
                  <span className={directory === '' ? undefined : 'mono'}>{directoryText(directory)}</span>
                  <span className="muted">
                    {allSources.isPending ? (
                      'Looking for its source…'
                    ) : source === undefined ? (
                      'No source yet'
                    ) : (
                      <Link className="mono" to={`/data-sources/sources/${encodeURIComponent(source.id)}`}>
                        {source.id}
                      </Link>
                    )}
                  </span>
                  {allSources.data && source === undefined && (
                    <button type="button" className="button small for-change" onClick={() => setAddingSource(directory)}>
                      <PlusIcon />
                      Add as source
                    </button>
                  )}
                </li>
              )
            })}
          </ul>
          <p className="muted">
            Each of these can become a source once. The files in it are then registered as datasets of that source,
            and their rows copied into tables the warehouse keeps when a dataset is loaded. Only the files in a
            directory itself are its files, not those in directories under it.
          </p>
        </div>
      </div>

      {addingSource !== null && (
        <NewDataSourceDialog
          connectionId={connection.id}
          isDirectory
          directory={addingSource}
          onClose={() => setAddingSource(null)}
          onCreated={(id) => {
            setAddingSource(null)
            navigate(`/data-sources/sources/${encodeURIComponent(id)}`)
          }}
        />
      )}
    </div>
  )
}
