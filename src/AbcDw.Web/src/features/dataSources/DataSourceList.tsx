import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { NavLink, useNavigate } from 'react-router'
import { dataSourceKeys, listDataSources } from '../../api/dataSources'
import { ErrorNote, Loading } from '../../components/Feedback'
import { PlusIcon, SearchIcon } from '../../components/icons'
import { NewDataSourceDialog } from './NewDataSourceDialog'

/** The data sources there are, each with how many datasets it has, and a way to find one and to create one. */
export function DataSourceList() {
  const sources = useQuery({ queryKey: dataSourceKeys.all, queryFn: listDataSources })
  const [search, setSearch] = useState('')
  const [creating, setCreating] = useState(false)
  const navigate = useNavigate()

  const wanted = search.trim().toLowerCase()
  const shown = (sources.data ?? []).filter((source) => source.id.includes(wanted))

  return (
    <aside className="list-pane" aria-label="Data sources">
      <header className="list-pane-header">
        <h2>Data sources</h2>
        <button type="button" className="button primary small" onClick={() => setCreating(true)}>
          <PlusIcon />
          New
        </button>
      </header>

      <label className="search">
        <SearchIcon />
        <input
          type="search"
          placeholder="Find a data source"
          aria-label="Find a data source"
          value={search}
          onChange={(event) => setSearch(event.target.value)}
        />
      </label>

      {sources.isPending ? (
        <Loading label="Loading data sources…" />
      ) : sources.isError ? (
        <div className="pad">
          <ErrorNote error={sources.error} onRetry={() => sources.refetch()} />
        </div>
      ) : shown.length === 0 ? (
        <p className="list-pane-empty">
          {sources.data.length === 0 ? 'There are no data sources yet.' : 'No data source has that in its ID.'}
        </p>
      ) : (
        <ul className="pane-list">
          {shown.map((source) => (
            <li key={source.id}>
              <NavLink
                to={`/data-sources/${encodeURIComponent(source.id)}`}
                className={({ isActive }) => (isActive ? 'active' : undefined)}
              >
                <span>{source.id}</span>
                <span className="count">
                  {source.datasetCount}
                  <span className="visually-hidden">{source.datasetCount === 1 ? ' dataset' : ' datasets'}</span>
                </span>
              </NavLink>
            </li>
          ))}
        </ul>
      )}

      {creating && (
        <NewDataSourceDialog
          onClose={() => setCreating(false)}
          onCreated={(id) => {
            setCreating(false)
            navigate(`/data-sources/${encodeURIComponent(id)}`)
          }}
        />
      )}
    </aside>
  )
}
