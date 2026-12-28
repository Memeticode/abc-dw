import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import { administrationKeys } from '../../api/administration'
import { isNotSetUp } from '../../api/client'
import {
  applyConnectionSecret,
  connectionKeys,
  dropConnection,
  encryptionLabels,
  getConnectionState,
  kindLabels,
  listConnections,
  previewApplyConnectionSecret,
  previewDropConnection,
  productNames,
  type Connection,
} from '../../api/connections'
import { dataSourceKeys, listDataSources, type DataSourceSummary } from '../../api/dataSources'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { KeyIcon, PencilIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { ChangeConnectionDialog } from './ChangeConnectionDialog'
import { NewConnectionDialog } from './NewConnectionDialog'

/**
 * The connections to other servers: where each goes, the login it signs in with, whether its
 * server answers, and the sources that are read through it, with the ways to make one, to
 * change one, and to delete one. This is the one place where a connection is managed. The
 * tree beside it shows the connections and reads through them, and changes none.
 *
 * A password is typed here and handed to the database. It is never shown again, here or
 * anywhere.
 */
export function ConnectionsCard() {
  const queryClient = useQueryClient()
  const [creating, setCreating] = useState(false)
  const [changing, setChanging] = useState<Connection | null>(null)
  const [dropping, setDropping] = useState<Connection | null>(null)
  const [applying, setApplying] = useState<Connection | null>(null)

  const connections = useQuery({ queryKey: connectionKeys.all, queryFn: listConnections })
  const sources = useQuery({ queryKey: dataSourceKeys.all, queryFn: listDataSources })

  return (
    <div className="connections-part">
      <header className="connections-head">
        <h3>Connections</h3>
        <button
          type="button"
          className="button primary small for-administrator"
          disabled={!connections.isSuccess}
          onClick={() => setCreating(true)}
        >
          <PlusIcon />
          New connection
        </button>
      </header>

      {connections.isPending ? (
        <Loading label="Loading the connections…" />
      ) : connections.isError ? (
        isNotSetUp(connections.error) ? (
          <div className="note" role="status">
            <p>
              Connections are recorded in the database, which is not set up yet. Set it up under{' '}
              <Link to="/administration/engine">Engine</Link> on the Administration page, and connections can be
              made here.
            </p>
          </div>
        ) : (
          <ErrorNote error={connections.error} onRetry={() => connections.refetch()} />
        )
      ) : connections.data.length === 0 ? (
        <p className="muted">
          There is no connection yet. One is made once for a server, however many of its databases become
          sources later.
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
                  <span className="th-label">Server</span>
                </th>
                <th scope="col">
                  <span className="th-label">Encrypted</span>
                </th>
                <th scope="col">
                  <span className="th-label">Login</span>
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
                <ConnectionRow
                  key={connection.id}
                  connection={connection}
                  sources={(sources.data ?? []).filter((source) => source.connectionId === connection.id)}
                  sourcesAreKnown={sources.isSuccess}
                  onChange={() => setChanging(connection)}
                  onDrop={() => setDropping(connection)}
                  onApplySecret={() => setApplying(connection)}
                />
              ))}
            </tbody>
          </table>
        </div>
      )}

      {creating && <NewConnectionDialog onClose={() => setCreating(false)} onCreated={() => setCreating(false)} />}

      {changing && <ChangeConnectionDialog connection={changing} onClose={() => setChanging(null)} />}

      {applying && (
        <ConfirmChangeDialog
          title={`Take secret ${applying.passwordSecret} again for connection ${applying.id}`}
          confirmLabel="Take the secret again"
          preview={() => previewApplyConnectionSecret(applying.id)}
          apply={() => applyConnectionSecret(applying.id)}
          onClose={() => setApplying(null)}
          onDone={() => {
            void queryClient.invalidateQueries({ queryKey: connectionKeys.connection(applying.id) })
            setApplying(null)
          }}
        >
          <p>
            The value the secret <span className="mono">{applying.passwordSecret}</span> has now is passed to the
            database as the password of this connection and of the sources on it. It is for a secret that was given
            another value outside AbcDw, which AbcDw does not see happen.
          </p>
        </ConfirmChangeDialog>
      )}

      {dropping && (
        <ConfirmChangeDialog
          title={`Delete connection ${dropping.id}`}
          confirmLabel="Delete connection"
          danger
          preview={() => previewDropConnection(dropping.id)}
          apply={() => dropConnection(dropping.id)}
          onClose={() => setDropping(null)}
          onDone={() => {
            setDropping(null)
            void queryClient.invalidateQueries({ queryKey: connectionKeys.all, exact: true })
            // The secret it signed in with, if any, is free of it.
            void queryClient.invalidateQueries({ queryKey: administrationKeys.secrets })
          }}
        >
          <p>
            This drops the connection's link from the database, with the password the database kept for it,
            and the record of the connection. No source is read through it. The server itself is not touched.
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}

interface ConnectionRowProps {
  connection: Connection
  /** The sources that are read through the connection. */
  sources: DataSourceSummary[]
  /** Whether the sources have been read: until then a connection is not offered for deleting. */
  sourcesAreKnown: boolean
  onChange: () => void
  onDrop: () => void
  /** Called to hand the database the value the connection's secret has now. */
  onApplySecret: () => void
}

/**
 * One connection: where it goes and as whom, what reads through it, and whether its server
 * answers, which is asked afresh each time the list is opened. What is wrong with it, a server
 * that was not reached or a link that no longer agrees with what was recorded, is said under it.
 */
function ConnectionRow({ connection, sources, sourcesAreKnown, onChange, onDrop, onApplySecret }: ConnectionRowProps) {
  const state = useQuery({
    queryKey: connectionKeys.state(connection.id),
    queryFn: () => getConnectionState(connection.id),
    staleTime: 0,
  })
  const inUse = sources.length > 0
  const notReached = state.isError || (state.data !== undefined && !state.data.reached)
  const problems = state.data?.problems ?? []

  return (
    <>
      <tr>
        <td className="wrap">
          <span className="mono">{connection.id}</span>
          <div className="muted">{kindLabels[connection.kind]}</div>
        </td>
        <td className="wrap">
          <span className="mono">
            {connection.server}:{connection.port}
          </span>
          <div className="muted">
            through <span className="mono">{connection.database}</span>
          </div>
        </td>
        <td className="wrap">{encryptionLabels[connection.encryption]}</td>
        <td className="wrap">
          <span className="mono">{connection.login}</span>
          <div className="muted">
            {connection.passwordSecret === null ? (
              'with a typed password'
            ) : (
              <>
                with secret <span className="mono">{connection.passwordSecret}</span>
              </>
            )}
          </div>
        </td>
        <td className="wrap">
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
          ) : notReached ? (
            <span className="badge danger">Not reachable</span>
          ) : (
            <>
              <span className="badge ok">Reachable</span>
              {state.data?.version && (
                <div className="muted">
                  {productNames[connection.kind]} {state.data.version}
                </div>
              )}
            </>
          )}
        </td>
        <td className="actions">
          {connection.passwordSecret !== null && (
            <button
              type="button"
              className="icon-button for-administrator"
              aria-label={`Take the secret again for connection ${connection.id}`}
              title="Take the secret's value again"
              onClick={onApplySecret}
            >
              <KeyIcon />
            </button>
          )}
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
      {(notReached || problems.length > 0) && (
        <tr className="row-note">
          <td colSpan={7}>
            {state.isError && <ErrorNote error={state.error} onRetry={() => state.refetch()} />}
            {state.data && !state.data.reached && (
              <div className="note error" role="alert">
                <p>The server was not reached. {state.data.error}</p>
                <button type="button" className="button small" onClick={() => state.refetch()}>
                  Try again
                </button>
              </div>
            )}
            {problems.length > 0 && (
              <div className="note warning" role="alert">
                <p>
                  <strong>The database no longer agrees with what was recorded.</strong>
                </p>
                <ul>
                  {problems.map((problem) => (
                    <li key={problem}>{problem}</li>
                  ))}
                </ul>
                <p>Nothing was changed to make up for it. Changing the connection sets both to what you enter.</p>
              </div>
            )}
          </td>
        </tr>
      )}
    </>
  )
}
