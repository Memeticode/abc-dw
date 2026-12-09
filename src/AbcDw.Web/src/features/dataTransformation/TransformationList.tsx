import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, NavLink } from 'react-router'
import { isUnderWay, listTransformations, transformationKeys } from '../../api/transformations'
import { ErrorNote, Loading } from '../../components/Feedback'
import { PlusIcon, SearchIcon } from '../../components/icons'
import { StatusBadge } from './StatusBadge'

/**
 * The transformations there are, each with how its latest refresh ended, with a way to find
 * one, to define a new one, and to get to the refresh runs.
 */
export function TransformationList() {
  const transformations = useQuery({
    queryKey: transformationKeys.all,
    queryFn: listTransformations,
    // While something is being refreshed, the list keeps up with it.
    refetchInterval: (query) =>
      query.state.data?.some((each) => each.latestExecution && isUnderWay(each.latestExecution.status)) ? 2000 : false,
  })
  const [search, setSearch] = useState('')

  const wanted = search.trim().toLowerCase()
  const shown = (transformations.data ?? []).filter(
    (each) => each.id.toLowerCase().includes(wanted) || (each.name ?? '').toLowerCase().includes(wanted),
  )

  return (
    <aside className="list-pane" aria-label="Transformations">
      <header className="list-pane-header">
        <h2>Transformations</h2>
        <Link className="button primary small" to="/data-transformation/new">
          <PlusIcon />
          New
        </Link>
      </header>

      <label className="search">
        <SearchIcon />
        <input
          type="search"
          placeholder="Find a transformation"
          aria-label="Find a transformation"
          value={search}
          onChange={(event) => setSearch(event.target.value)}
        />
      </label>

      <NavLink
        to="/data-transformation"
        end
        className={({ isActive }) => (isActive ? 'active runs-link' : 'runs-link')}
      >
        Refresh runs
      </NavLink>

      {transformations.isPending ? (
        <Loading label="Loading transformations…" />
      ) : transformations.isError ? (
        <div className="pad">
          <ErrorNote error={transformations.error} onRetry={() => transformations.refetch()} />
        </div>
      ) : shown.length === 0 ? (
        <p className="list-pane-empty">
          {transformations.data.length === 0 ? 'There are no transformations yet.' : 'No transformation has that in its name.'}
        </p>
      ) : (
        <ul className="pane-list">
          {shown.map((each) => (
            <li key={each.id}>
              <NavLink
                to={`/data-transformation/transformations/${encodeURIComponent(each.id)}`}
                className={({ isActive }) => (isActive ? 'active transformation-item' : 'transformation-item')}
                title={each.name ?? undefined}
              >
                <span className="mono">{each.id}</span>
                {each.latestExecution ? (
                  <StatusBadge status={each.latestExecution.status} />
                ) : (
                  <span className="badge">Never refreshed</span>
                )}
              </NavLink>
            </li>
          ))}
        </ul>
      )}
    </aside>
  )
}
