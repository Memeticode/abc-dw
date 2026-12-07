import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { NavLink, useNavigate } from 'react-router'
import { connectionKeys, kindLabels, listConnections } from '../../api/connections'
import { ErrorNote, Loading } from '../../components/Feedback'
import { PlusIcon, SearchIcon } from '../../components/icons'
import { NewConnectionDialog } from './NewConnectionDialog'

/**
 * The address of the connection that is built in: this database itself. It has a hyphen,
 * which no connection's ID can have, so it is never taken for one.
 */
export const thisDatabasePath = '/data-sources/connections/this-database'

/** The connections there are, with a way to find one and to make one. This database is always the first. */
export function ConnectionList() {
  const connections = useQuery({ queryKey: connectionKeys.all, queryFn: listConnections })
  const [search, setSearch] = useState('')
  const [creating, setCreating] = useState(false)
  const navigate = useNavigate()

  const wanted = search.trim().toLowerCase()
  const shown = (connections.data ?? []).filter((connection) => connection.id.includes(wanted))
  const showsThisDatabase = 'this database'.includes(wanted)

  return (
    <aside className="list-pane" aria-label="Connections">
      <header className="list-pane-header">
        <h2>Connections</h2>
        <button type="button" className="button primary small" onClick={() => setCreating(true)}>
          <PlusIcon />
          New
        </button>
      </header>

      <label className="search">
        <SearchIcon />
        <input
          type="search"
          placeholder="Find a connection"
          aria-label="Find a connection"
          value={search}
          onChange={(event) => setSearch(event.target.value)}
        />
      </label>

      {connections.isPending ? (
        <Loading label="Loading connections…" />
      ) : connections.isError ? (
        <div className="pad">
          <ErrorNote error={connections.error} onRetry={() => connections.refetch()} />
        </div>
      ) : (
        <ul className="pane-list">
            {showsThisDatabase && (
              <li>
                <NavLink to={thisDatabasePath} className={({ isActive }) => (isActive ? 'active' : undefined)}>
                  <span className="plain">This database</span>
                  <span className="count">built in</span>
                </NavLink>
              </li>
            )}
            {shown.map((connection) => (
              <li key={connection.id}>
                <NavLink
                  to={`/data-sources/connections/${encodeURIComponent(connection.id)}`}
                  className={({ isActive }) => (isActive ? 'active' : undefined)}
                >
                  <span>{connection.id}</span>
                  <span className="count">{kindLabels[connection.kind]}</span>
                </NavLink>
              </li>
            ))}
            {shown.length === 0 && (
              <li className="pane-list-note">
                {connections.data.length === 0
                  ? 'No connection to another server has been made yet.'
                  : 'No connection to another server has that in its ID.'}
              </li>
            )}
        </ul>
      )}

      {creating && (
        <NewConnectionDialog
          onClose={() => setCreating(false)}
          onCreated={(id) => {
            setCreating(false)
            navigate(`/data-sources/connections/${encodeURIComponent(id)}`)
          }}
        />
      )}
    </aside>
  )
}
