import { useQuery } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { Link, NavLink, useLocation } from 'react-router'
import { isSettling, listTransformations, transformationKeys } from '../../api/transformations'
import { ErrorNote, Loading } from '../../components/Feedback'
import { ChevronRightIcon, HierarchyIcon, HistoryIcon, PlusIcon, SearchIcon, TagIcon } from '../../components/icons'
import {
  refreshDotLabel,
  refreshStandingOf,
  refreshStandings,
  refreshText,
  refreshTone,
  validationStandingOf,
  validationStandings,
  validationText,
  type RefreshStanding,
  type ValidationStanding,
} from './standings'
import { StatusDot } from './StatusDot'
import { ValidationStatusBadge } from './ValidationBadges'

/**
 * What the feature holds, under four headings. Transformations opens and closes the list of
 * them, each with a dot before its ID for how its latest refresh ended and a badge after it
 * for what its validations come to, with a way to find one by its name or its tags, to show
 * only those that stand a certain way or are marked with a tag, and to define a new one. Graph, Refresh, and Metadata show nothing
 * here: each opens its view beside the list.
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
  const [refreshWanted, setRefreshWanted] = useState<RefreshStanding | null>(null)
  const [validationWanted, setValidationWanted] = useState<ValidationStanding | null>(null)
  // The tag the list is narrowed to, by its number, since its name can change while the list is open.
  const [tagWanted, setTagWanted] = useState<number | null>(null)

  const all = transformations.data ?? []
  const wanted = search.trim().toLowerCase()
  const filtering = refreshWanted !== null || validationWanted !== null || tagWanted !== null
  const shown = all.filter(
    (each) =>
      [each.id, each.name ?? '', each.description ?? '', ...each.tags.map((tag) => tag.name)].some((text) =>
        text.toLowerCase().includes(wanted),
      ) &&
      (refreshWanted === null || refreshStandingOf(each) === refreshWanted) &&
      (validationWanted === null || validationStandingOf(each) === validationWanted) &&
      (tagWanted === null || each.tags.some((tag) => tag.id === tagWanted)),
  )

  // A tag is offered when a transformation is marked with it, in order of the tags' names, with how many are.
  const tagChoices = [...new Map(all.flatMap((each) => each.tags).map((tag) => [tag.id, tag])).values()]
    .sort((one, other) => one.name.toLowerCase().localeCompare(other.name.toLowerCase()))
    .map((tag) => ({ tag, count: all.filter((each) => each.tags.some((has) => has.id === tag.id)).length }))

  // A way of standing is offered when a transformation stands that way, and when it is the one
  // that is chosen, so that what is chosen can still be seen once nothing stands that way.
  const refreshChoices = refreshStandings
    .map((standing) => ({ standing, count: all.filter((each) => refreshStandingOf(each) === standing).length }))
    .filter((choice) => choice.count > 0 || choice.standing === refreshWanted)
  const validationChoices = validationStandings
    .map((standing) => ({ standing, count: all.filter((each) => validationStandingOf(each) === standing).length }))
    .filter((choice) => choice.count > 0 || choice.standing === validationWanted)
  const showEveryOne = () => {
    setRefreshWanted(null)
    setValidationWanted(null)
    setTagWanted(null)
  }

  // Refreshing is the schedules, the runs, and each run.
  const inHistory = /^\/data-transformation\/(runs(\/.*)?|schedules)\/?$/.test(location.pathname)

  return (
    <aside className="list-pane" aria-label="Data transformation">
      {/* The two views of all the transformations come first, and the list of them after. */}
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
          to="/data-transformation/schedules"
          className={inHistory ? 'active list-pane-heading' : 'list-pane-heading'}
          aria-current={inHistory ? 'page' : undefined}
        >
          <span className="tree-toggle">
            <HistoryIcon />
          </span>
          Refresh
        </Link>
      </h2>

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
          <Link className="button primary small for-change" to="/data-transformation/new">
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
          {all.length > 0 && (
            <div className="list-filters">
              <select
                aria-label="Show only the transformations whose last refresh went one way"
                className={refreshWanted === null ? undefined : 'chosen'}
                value={refreshWanted ?? ''}
                onChange={(event) =>
                  setRefreshWanted(event.target.value === '' ? null : (event.target.value as RefreshStanding))
                }
              >
                <option value="">Any refresh status</option>
                {refreshChoices.map((choice) => (
                  <option key={choice.standing} value={choice.standing}>
                    {refreshText(choice.standing)} ({choice.count})
                  </option>
                ))}
              </select>
              <select
                aria-label="Show only the transformations whose validations come to one thing"
                className={validationWanted === null ? undefined : 'chosen'}
                value={validationWanted ?? ''}
                onChange={(event) =>
                  setValidationWanted(event.target.value === '' ? null : (event.target.value as ValidationStanding))
                }
              >
                <option value="">Any validation status</option>
                {validationChoices.map((choice) => (
                  <option key={choice.standing} value={choice.standing}>
                    {validationText(choice.standing)} ({choice.count})
                  </option>
                ))}
              </select>
              {/* Offered once a transformation is marked with a tag, and while one is chosen that no longer marks any. */}
              {(tagChoices.length > 0 || tagWanted !== null) && (
                <select
                  aria-label="Show only the transformations that are marked with one tag"
                  className={tagWanted === null ? undefined : 'chosen'}
                  value={tagWanted ?? ''}
                  onChange={(event) => setTagWanted(event.target.value === '' ? null : Number(event.target.value))}
                >
                  <option value="">Any tag</option>
                  {tagWanted !== null && !tagChoices.some((choice) => choice.tag.id === tagWanted) && (
                    <option value={tagWanted}>A tag that marks none (0)</option>
                  )}
                  {tagChoices.map((choice) => (
                    <option key={choice.tag.id} value={choice.tag.id}>
                      {choice.tag.name} ({choice.count})
                    </option>
                  ))}
                </select>
              )}
            </div>
          )}

          {transformations.isPending ? (
            <Loading label="Loading transformations…" />
          ) : transformations.isError ? (
            <div className="pad">
              <ErrorNote error={transformations.error} onRetry={() => transformations.refetch()} />
            </div>
          ) : shown.length === 0 ? (
            <div className="list-pane-empty">
              <p>
                {transformations.data.length === 0
                  ? 'There are no transformations yet.'
                  : !filtering
                    ? 'No transformation has that in its ID, its name, its description, or its tags.'
                    : wanted === ''
                      ? 'No transformation is like that.'
                      : 'No transformation that is like that has that in its ID, its name, its description, or its tags.'}
              </p>
              {filtering && (
                <button type="button" className="button small" onClick={showEveryOne}>
                  Show every one
                </button>
              )}
            </div>
          ) : (
            <ul className="pane-list">
              {shown.map((each) => (
                <li key={each.id}>
                  <NavLink
                    to={`/data-transformation/transformations/${encodeURIComponent(each.id)}`}
                    className={({ isActive }) => (isActive ? 'active transformation-item' : 'transformation-item')}
                    // What it is called, what it is for, and what it is marked with, which the search finds it by as well as its ID.
                    title={
                      [each.name, each.description, each.tags.length > 0 ? `Tags: ${each.tags.map((tag) => tag.name).join(', ')}` : null]
                        .filter((text) => text !== null)
                        .join('\n\n') || undefined
                    }
                  >
                    <StatusDot tone={refreshTone[refreshStandingOf(each)]} label={refreshDotLabel(each)} />
                    <span className="item-body">
                      <span className="mono">{each.id}</span>
                      <ValidationStatusBadge summary={each.validations} quiet />
                    </span>
                  </NavLink>
                </li>
              ))}
            </ul>
          )}
        </div>
      </section>

      {/* What transformations are described with besides their definitions, such as the tags, comes last. */}
      <h2 className="list-pane-section">
        <NavLink
          to="/data-transformation/metadata"
          className={({ isActive }) => (isActive ? 'active list-pane-heading' : 'list-pane-heading')}
        >
          <span className="tree-toggle">
            <TagIcon />
          </span>
          Metadata
        </NavLink>
      </h2>
    </aside>
  )
}
