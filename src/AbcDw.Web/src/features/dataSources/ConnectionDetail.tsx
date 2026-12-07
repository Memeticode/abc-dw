import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router'
import { ApiError } from '../../api/client'
import {
  connectionKeys,
  dropConnection,
  getConnection,
  getConnectionState,
  kindLabels,
  previewDropConnection,
  productNames,
  type Connection,
} from '../../api/connections'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { PencilIcon, TrashIcon } from '../../components/icons'
import { ChangeConnectionDialog } from './ChangeConnectionDialog'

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

function Loaded({ connection }: { connection: Connection }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [changing, setChanging] = useState(false)
  const [dropping, setDropping] = useState(false)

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
            </span>{' '}
            · as <span className="mono">{connection.login}</span>
          </p>
        </div>
        <div className="detail-actions">
          <button type="button" className="button" onClick={() => setChanging(true)}>
            <PencilIcon />
            Change connection
          </button>
          <button type="button" className="button danger" onClick={() => setDropping(true)}>
            <TrashIcon />
            Delete connection
          </button>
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
              <dt>Connects through database</dt>
              <dd className="mono">{connection.database}</dd>
            </div>
            <div>
              <dt>Login</dt>
              <dd className="mono">{connection.login}</dd>
            </div>
            <div>
              <dt>Password</dt>
              <dd className="muted">Kept by the database with the connection. It is not shown.</dd>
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

          {state.isError && <ErrorNote error={state.error} onRetry={() => state.refetch()} />}
          {state.data && !state.data.reached && (
            <div className="note error" role="alert">
              <p>The server was not reached. {state.data.error}</p>
              <button type="button" className="button small" onClick={() => state.refetch()}>
                Try again
              </button>
            </div>
          )}
          {state.data && state.data.problems.length > 0 && (
            <div className="note warning" role="alert">
              <p>
                <strong>The database no longer agrees with what was recorded.</strong>
              </p>
              <ul>
                {state.data.problems.map((problem) => (
                  <li key={problem}>{problem}</li>
                ))}
              </ul>
              <p>Nothing was changed to make up for it. Changing the connection sets both to what you enter.</p>
            </div>
          )}
        </div>

        <div className="panel connection-card">
          <header className="connection-card-header">
            <h3>Databases on the server</h3>
          </header>
          {state.data?.reached ? (
            <ul className="name-list">
              {state.data.databases.map((database) => (
                <li key={database} className="mono">
                  {database}
                </li>
              ))}
            </ul>
          ) : (
            <p className="muted">
              {state.isPending ? 'Checking…' : 'They are listed once the server is reached.'}
            </p>
          )}
          <p className="muted">
            Each of these can become a source that is read through this connection. That is not built yet.
          </p>
        </div>
      </div>

      {changing && <ChangeConnectionDialog connection={connection} onClose={() => setChanging(false)} />}

      {dropping && (
        <ConfirmChangeDialog
          title={`Delete connection ${connection.id}`}
          confirmLabel="Delete connection"
          danger
          preview={() => previewDropConnection(connection.id)}
          apply={() => dropConnection(connection.id)}
          onClose={() => setDropping(false)}
          onDone={() => {
            navigate('/data-sources/connections')
            void queryClient.invalidateQueries({ queryKey: connectionKeys.all, exact: true })
          }}
        >
          <p>
            This drops the connection's link from the database, with the password the database kept for it,
            and the record of the connection. The server itself is not touched.
          </p>
        </ConfirmChangeDialog>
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
            nothing to connect and no login to keep. Every source there is so far reads from here.
          </p>
          <p>
            <Link to="/data-sources/sources">See the sources.</Link> Where this database is, and whether it can
            be reached, is shown on the <Link to="/administration">Administration page</Link>.
          </p>
        </div>
      </div>
    </div>
  )
}
