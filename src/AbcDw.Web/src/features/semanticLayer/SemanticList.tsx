import { useQuery } from '@tanstack/react-query'
import { useState, type CSSProperties } from 'react'
import { NavLink, useNavigate } from 'react-router'
import { allLabelOf, getSemanticLayer, labelOf, semanticKeys, type Entity } from '../../api/semantic'
import { ErrorNote, Loading } from '../../components/Feedback'
import { ChevronRightIcon, HierarchyIcon, PlusIcon, SearchIcon } from '../../components/icons'
import { EntityDialog } from './EntityDialog'
import { PopulationDialog } from './PopulationDialog'
import { entityPath, populationPath, semanticPath } from './words'

const matches = (named: { id: string; name?: string; description?: string }, wanted: string) =>
  [named.id, named.name ?? '', named.description ?? ''].some((text) => text.toLowerCase().includes(wanted))

/** An entity is found by what one of its things is called and by what all of them are called together. */
const entityMatches = (entity: Entity, wanted: string) =>
  matches(entity, wanted) || (entity.universalPopulation?.name ?? '').toLowerCase().includes(wanted)

/**
 * The entities there are, each under what all its things are called together and with its
 * populations under it, with a way to find one by its ID, a name, or its description, and to
 * define a new entity or a new population of one. Above them is the way to the graph of them all.
 */
export function SemanticList() {
  const layer = useQuery({ queryKey: semanticKeys.layer, queryFn: getSemanticLayer })
  const navigate = useNavigate()
  const [search, setSearch] = useState('')
  // Every entity shows its populations until it is folded.
  const [folded, setFolded] = useState<ReadonlySet<string>>(new Set())
  const [defining, setDefining] = useState<'entity' | { populationOf: string } | null>(null)

  const wanted = search.trim().toLowerCase()
  const populationsOf = (entity: Entity) =>
    (layer.data?.populations ?? []).filter((population) => population.comprisedOf === entity.id)
  // An entity that was searched for comes with all its populations, and one that was not with those that were.
  const shown = (layer.data?.entities ?? [])
    .map((entity) => ({
      entity,
      populations: populationsOf(entity).filter(
        (population) => wanted === '' || entityMatches(entity, wanted) || matches(population, wanted),
      ),
    }))
    .filter(({ entity, populations }) => wanted === '' || entityMatches(entity, wanted) || populations.length > 0)

  const toggle = (entity: string) => {
    const next = new Set(folded)
    if (!next.delete(entity)) {
      next.add(entity)
    }

    setFolded(next)
  }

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
          <h2>Entities</h2>
          <button
            type="button"
            className="button primary small for-change"
            disabled={!layer.isSuccess}
            onClick={() => setDefining('entity')}
          >
            <PlusIcon />
            New
          </button>
        </header>

        <label className="search">
          <SearchIcon />
          <input
            type="search"
            placeholder="Find an entity or a population"
            aria-label="Find an entity or a population"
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
            {layer.data.entities.length === 0
              ? 'There are no entities yet.'
              : 'No entity or population has that in its ID, its name, or its description.'}
          </p>
        ) : (
          <ul className="tree">
            {shown.map(({ entity, populations }) => {
              const open = wanted !== '' || !folded.has(entity.id)
              return (
                <li key={entity.id}>
                  <div className="tree-row" style={{ '--level': 0 } as CSSProperties}>
                    {populations.length > 0 ? (
                      <button
                        type="button"
                        className={open ? 'tree-toggle open' : 'tree-toggle'}
                        aria-expanded={open}
                        aria-label={`${open ? 'Hide' : 'Show'} the populations of ${allLabelOf(entity)}`}
                        onClick={() => toggle(entity.id)}
                      >
                        <ChevronRightIcon />
                      </button>
                    ) : (
                      <span className="tree-toggle" />
                    )}
                    <NavLink
                      to={entityPath(entity.id)}
                      className={({ isActive }) => (isActive ? 'tree-link active' : 'tree-link')}
                      title={[
                        entity.universalPopulation?.name === undefined ? entity.id : `${entity.id} · each one: ${labelOf(entity)}`,
                        entity.description,
                      ]
                        .filter((text) => text !== undefined)
                        .join('\n\n')}
                    >
                      <span className="tree-name plain">{allLabelOf(entity)}</span>
                    </NavLink>
                    <button
                      type="button"
                      className="icon-button tree-add for-change"
                      aria-label={`New population of ${allLabelOf(entity)}`}
                      title="Define a population of it"
                      onClick={() => setDefining({ populationOf: entity.id })}
                    >
                      <PlusIcon />
                    </button>
                  </div>
                  {open && populations.length > 0 && (
                    <ul>
                      {populations.map((population) => (
                        <li key={population.id}>
                          <div className="tree-row" style={{ '--level': 1 } as CSSProperties}>
                            <span className="tree-toggle" />
                            <NavLink
                              to={populationPath(population.id)}
                              className={({ isActive }) => (isActive ? 'tree-link active' : 'tree-link')}
                              title={[population.id, population.description].filter((text) => text !== undefined).join('\n\n')}
                            >
                              <span className="tree-name plain">{labelOf(population)}</span>
                            </NavLink>
                          </div>
                        </li>
                      ))}
                    </ul>
                  )}
                </li>
              )
            })}
          </ul>
        )}
      </section>

      {layer.data && defining === 'entity' && (
        <EntityDialog
          layer={layer.data}
          onClose={() => setDefining(null)}
          onSaved={(id) => {
            setDefining(null)
            void navigate(entityPath(id))
          }}
        />
      )}
      {layer.data && defining !== null && defining !== 'entity' && (
        <PopulationDialog
          layer={layer.data}
          comprisedOf={defining.populationOf}
          onClose={() => setDefining(null)}
          onSaved={(id) => {
            setDefining(null)
            void navigate(populationPath(id))
          }}
        />
      )}
    </aside>
  )
}
