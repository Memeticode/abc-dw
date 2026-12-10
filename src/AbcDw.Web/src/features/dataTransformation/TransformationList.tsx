import { useQuery } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { Link, NavLink, useLocation } from 'react-router'
import { isSettling, listTransformations, transformationKeys } from '../../api/transformations'
import { ErrorNote, Loading } from '../../components/Feedback'
import { ChevronRightIcon, HierarchyIcon, HistoryIcon, PlusIcon, SearchIcon } from '../../components/icons'
import { StatusBadge } from './StatusBadge'
import { ValidationStatusBadge } from './ValidationBadges'

/**
 * What the feature holds, under three headings. Transformations opens and closes the list of
 * them, each with how its latest refresh ended and what its validations come to, with a way
 * to find one and to define a new one. Graph and Refresh show nothing here: each opens its
 * view beside the list.
 */
export function TransformationList() {
  const listId = useId()
  const location = useLocation()
  const transformations = useQuery({
    queryKey: transformationKeys.all,
    queryFn: listTransformations,
    // While something is being refreshed, and its validations are checked after that, the list keeps up with it.
    refetchInterval: (query) => (query.state.data?.some((each) => isSettling(each.latestExecution)) ? 2000 : false),
  })
  const [open, setOpen] = useState(true)
  const [search, setSearch] = useState('')

  const wanted = search.trim().toLowerCase()
  const shown = (transformations.data ?? []).filter(
    (each) => each.id.toLowerCase().includes(wanted) || (each.name ?? '').toLowerCase().includes(wanted),
  )

  // The refresh history is the runs and each run, which is also what the feature opens on.
  const inHistory = /^\/data-transformation(\/runs\/.*)?\/?$/.test(location.pathname)

  return (
    <aside className="list-pane" aria-label="Data transformation">
      <section className="list-pane-section">
        <header className="list-pane-header">
          <h2>
            <button
              type="button"
              className="list-pane-heading"
              aria-expanded={open}
              aria-controls={listId}
              onClick={() => setOpen((was) => !was)}
            >
              <span className={open ? 'tree-toggle open' : 'tree-toggle'}>
                <ChevronRightIcon />
              </span>
              Transformations
            </button>
          </h2>
          <Link className="button primary small" to="/data-transformation/new">
            <PlusIcon />
            New
          </Link>
        </header>

        <div id={listId} className="list-pane-section-body" hidden={!open}>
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

          {transformations.isPending ? (
            <Loading label="Loading transformations…" />
          ) : transformations.isError ? (
            <div className="pad">
              <ErrorNote error={transformations.error} onRetry={() => transformations.refetch()} />
            </div>
          ) : shown.length === 0 ? (
            <p className="list-pane-empty">
              {transformations.data.length === 0
                ? 'There are no transformations yet.'
                : 'No transformation has that in its name.'}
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
                    <span className="item-badges">
                      {each.latestExecution ? (
                        <StatusBadge status={each.latestExecution.status} />
                      ) : (
                        <span className="badge">Never refreshed</span>
                      )}
                      <ValidationStatusBadge summary={each.validations} quiet />
                    </span>
                  </NavLink>
                </li>
              ))}
            </ul>
          )}
        </div>
      </section>

      <h2 className="list-pane-section">
        <NavLink
          to="/data-transformation/graph"
          className={({ isActive }) => (isActive ? 'active list-pane-heading' : 'list-pane-heading')}
        >
          <span className="tree-toggle">
            <HierarchyIcon />
          </span>
          Graph
        </NavLink>
      </h2>

      <h2 className="list-pane-section">
        <Link
          to="/data-transformation"
          className={inHistory ? 'active list-pane-heading' : 'list-pane-heading'}
          aria-current={inHistory ? 'page' : undefined}
        >
          <span className="tree-toggle">
            <HistoryIcon />
          </span>
          Refresh
        </Link>
      </h2>
    </aside>
  )
}
