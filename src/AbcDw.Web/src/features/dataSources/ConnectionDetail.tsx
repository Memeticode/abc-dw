import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router'
import { ApiError } from '../../api/client'
import {
  connectionKeys,
  getConnection,
  getConnectionState,
  kindLabels,
  listConnections,
  productNames,
  type Connection,
} from '../../api/connections'
import { dataSourceKeys, listDataSources } from '../../api/dataSources'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { PlusIcon } from '../../components/icons'
import { useAllowed } from '../../shell/session'
import { NewDataSourceDialog } from './NewDataSourceDialog'
import { sourceReading } from './registered'

/** The connection the address names. Opening another connection starts this view afresh. */
export function ConnectionDetail() {
  const { connectionId = '' } = useParams()
  return <Detail key={connectionId} id={connectionId} />
}

function Detail({ id }: { id: string }) {
  const connection = useQuery({ queryKey: connectionKeys.definition(id), queryFn: () => getConnection(id) })

  if (connection.isPending) {
    return <Loading label="Loading the connection…" />
  }

  if (connection.isError) {
    return connection.error instanceof ApiError && connection.error.status === 404 ? (
      <EmptyState title="There is no such connection">
        Nothing is called <strong className="mono">{id}</strong>. It may have been deleted. Pick another
        connection on the left.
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
 * A connection as someone who registers sources needs it: which server it reaches, and the
 * databases on that server, each of which can become a source. What it signs in with is not
 * part of this, and it is not changed or deleted from here: a connection is managed under
 * Connections, at the top of the list, which is not shown to everyone who is shown this.
 */
function Loaded({ connection }: { connection: Connection }) {
  const navigate = useNavigate()
  const allowed = useAllowed()

  // The database a new source is being made for, or null when none is.
  const [addingSource, setAddingSource] = useState<string | null>(null)

  // The sources that are read through this connection.
  const allSources = useQuery({ queryKey: dataSourceKeys.all, queryFn: listDataSources })
  const sources = (allSources.data ?? []).filter((source) => source.connectionId === connection.id)

  // A database can be a source through another connection to the same server.
  const connections = useQuery({ queryKey: connectionKeys.all, queryFn: listConnections })

  // Whether the server answers is asked afresh each time the connection is opened, apart
  // from what was recorded, so the page is not empty while a server that is slow is waited for.
  const state = useQuery({
    queryKey: connectionKeys.state(connection.id),
    queryFn: () => getConnectionState(connection.id),
    staleTime: 0,
  })

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <h2 className="mono">{connection.id}</h2>
          <p className="muted">
            {kindLabels[connection.kind]} ·{' '}
            <span className="mono">
              {connection.server}:{connection.port}
            </span>
          </p>
        </div>
      </header>

      <div className="detail-body">
        <div className="panel connection-card">
          <header className="connection-card-header">
            <h3>Server</h3>
            {state.isPending ? (
              <span className="badge">Checking…</span>
            ) : state.data?.reached ? (
              <span className="badge ok">Reachable</span>
            ) : (
              <span className="badge danger">Not reachable</span>
            )}
          </header>

          <dl className="values">
            <div>
              <dt>Kind</dt>
              <dd>{kindLabels[connection.kind]}</dd>
            </div>
            <div>
              <dt>Server</dt>
              <dd className="mono">{connection.server}</dd>
            </div>
            <div>
              <dt>Port</dt>
              <dd className="mono">{connection.port}</dd>
            </div>
            <div>
              <dt>Version</dt>
              <dd>
                {state.data?.version ? (
                  `${productNames[connection.kind]} ${state.data.version}`
                ) : (
                  <span className="null">{state.isPending ? 'Checking…' : 'Unknown'}</span>
                )}
              </dd>
            </div>
          </dl>

          {/* Why it was not reached can name the login, so it is said where the connection is managed. */}
          {(state.isError || (state.data && !state.data.reached)) && (
            <div className="note error" role="alert">
              <p>
                The server was not reached.{' '}
                {allowed.seeAdministration ? (
                  <>
                    Why is said where connections are managed, under{' '}
                    <Link to="/data-sources/connections">Connections</Link> at the top of the list.
                  </>
                ) : (
                  'Why is said where connections are managed, which takes an engineer or an administrator.'
                )}
              </p>
              <button type="button" className="button small" onClick={() => state.refetch()}>
                Try again
              </button>
            </div>
          )}
        </div>

        <div className="panel connection-card">
          <header className="connection-card-header">
            <h3>Databases on the server</h3>
          </header>
          {state.data?.reached ? (
            <ul className="database-list">
              {state.data.databases.map((database) => {
                const reading = sourceReading(connection, database, allSources.data ?? [], connections.data ?? [connection])
                return (
                  <li key={database}>
                    <span className="mono">{database}</span>
                    <span className="muted">
                      {allSources.isPending || connections.isPending ? (
                        'Looking for its source…'
                      ) : reading === undefined ? (
                        'No source yet'
                      ) : (
                        <>
                          <Link className="mono" to={`/data-sources/sources/${encodeURIComponent(reading.id)}`}>
                            {reading.id}
                          </Link>
                          {reading.connectionId !== connection.id && ` (through connection ${reading.connectionId})`}
                        </>
                      )}
                    </span>
                    {allSources.data && connections.data && reading === undefined && (
                      <button type="button" className="button small for-change" onClick={() => setAddingSource(database)}>
                        <PlusIcon />
                        Add as source
                      </button>
                    )}
                  </li>
                )
              })}
            </ul>
          ) : (
            <p className="muted">
              {state.isPending ? 'Checking…' : 'They are listed once the server is reached.'}
            </p>
          )}
          <p className="muted">
            Each of these can become a source once, read through this connection. Its tables and views are
            then registered as datasets of that source.
          </p>
          {sources.some((source) => !(state.data?.reached && state.data.databases.includes(source.database ?? ''))) && (
            <p className="muted">
              Sources on this connection:{' '}
              {sources.map((source, index) => (
                <span key={source.id}>
                  {index > 0 && ', '}
                  <Link className="mono" to={`/data-sources/sources/${encodeURIComponent(source.id)}`}>
                    {source.id}
                  </Link>{' '}
                  (<span className="mono">{source.database}</span>)
                </span>
              ))}
            </p>
          )}
        </div>
      </div>

      {addingSource !== null && (
        <NewDataSourceDialog
          connectionId={connection.id}
          database={addingSource}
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

/** The connection that is built in: this database itself, which needs nothing to be reached. */
export function ThisDatabaseConnection() {
  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <h2>This database</h2>
          <p className="muted">Built in · the database AbcDw itself runs on</p>
        </div>
      </header>
      <div className="detail-body">
        <div className="panel connection-card">
          <p>
            The tables and views that are already in this database are read where they are, so there is
            nothing to connect and no login to keep. A source reads from here unless it was given a
            connection.
          </p>
          <p>
            The sources that read it are under it on the left. Where this database is, and whether it can
            be reached, is shown under <Link to="/administration/engine">Engine</Link> on the
            Administration page.
          </p>
        </div>
      </div>
    </div>
  )
}
