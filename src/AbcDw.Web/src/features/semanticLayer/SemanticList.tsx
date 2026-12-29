import { useQuery } from '@tanstack/react-query'
import { useState, type CSSProperties } from 'react'
import { NavLink, useNavigate } from 'react-router'
import { getSemanticLayer, pluralLabelOf, semanticKeys, type Population } from '../../api/semantic'
import { ErrorNote, Loading } from '../../components/Feedback'
import { HierarchyIcon, PlusIcon, SearchIcon } from '../../components/icons'
import { PopulationDialog } from './PopulationDialog'
import { populationPath, semanticPath } from './words'

/** A population is found by either of its IDs, by what one of its entities is called, by what all of them are called together, and by its description. */
const matches = (population: Population, wanted: string) =>
  [population.pluralId, population.singularId, population.pluralName ?? '', population.singularName ?? '', population.description ?? ''].some((text) =>
    text.toLowerCase().includes(wanted),
  )

/**
 * The populations there are, each under what all its entities are called together, with a
 * way to find one by an ID, a name, or its description, and to define a new one. Above them is
 * the way to the graph of them all.
 */
export function SemanticList() {
  const layer = useQuery({ queryKey: semanticKeys.layer, queryFn: getSemanticLayer })
  const navigate = useNavigate()
  const [search, setSearch] = useState('')
  const [defining, setDefining] = useState(false)

  const wanted = search.trim().toLowerCase()
  const shown = (layer.data?.populations ?? []).filter((population) => wanted === '' || matches(population, wanted))

  return (
    <aside className="list-pane" aria-label="Semantic layer">
      <h2 className="list-pane-section">
        <NavLink
          to={semanticPath}
          end
          className={({ isActive }) => (isActive ? 'active list-pane-heading' : 'list-pane-heading')}
        >
          <span className="tree-toggle">
            <HierarchyIcon />
          </span>
          Graph
        </NavLink>
      </h2>

      <section className="list-pane-section">
        <header className="list-pane-header">
          <h2>Populations</h2>
          <button type="button" className="button primary small for-change" disabled={!layer.isSuccess} onClick={() => setDefining(true)}>
            <PlusIcon />
            New
          </button>
        </header>

        <label className="search">
          <SearchIcon />
          <input
            type="search"
            placeholder="Find a population"
            aria-label="Find a population"
            value={search}
            onChange={(event) => setSearch(event.target.value)}
          />
        </label>

        {layer.isPending ? (
          <Loading label="Loading the semantic layer…" />
        ) : layer.isError ? (
          <div className="pad">
            <ErrorNote error={layer.error} onRetry={() => layer.refetch()} />
          </div>
        ) : shown.length === 0 ? (
          <p className="list-pane-empty">
            {layer.data.populations.length === 0
              ? 'There are no populations yet.'
              : 'No population has that in its IDs, its names, or its description.'}
          </p>
        ) : (
          <ul className="tree">
            {shown.map((population) => (
              <li key={population.pluralId}>
                <div className="tree-row" style={{ '--level': 0 } as CSSProperties}>
                  <span className="tree-toggle" />
                  <NavLink
                    to={populationPath(population.pluralId)}
                    className={({ isActive }) => (isActive ? 'tree-link active' : 'tree-link')}
                    title={[
                      `${population.pluralId} · entity: ${population.singularId}${population.singularName === undefined ? '' : ` (${population.singularName})`}`,
                      population.description,
                    ]
                      .filter((text) => text !== undefined)
                      .join('\n\n')}
                  >
                    <span className="tree-name plain">{pluralLabelOf(population)}</span>
                  </NavLink>
                </div>
              </li>
            ))}
          </ul>
        )}
      </section>

      {layer.data && defining && (
        <PopulationDialog
          layer={layer.data}
          onClose={() => setDefining(false)}
          onSaved={(pluralId) => {
            setDefining(false)
            void navigate(populationPath(pluralId))
          }}
        />
      )}
    </aside>
  )
}
