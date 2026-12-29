import { useQuery } from '@tanstack/react-query'
import { useState, type CSSProperties } from 'react'
import { NavLink, useNavigate } from 'react-router'
import { allLabelOf, getSemanticLayer, labelOf, semanticKeys, type Entity } from '../../api/semantic'
import { ErrorNote, Loading } from '../../components/Feedback'
import { HierarchyIcon, PlusIcon, SearchIcon } from '../../components/icons'
import { EntityDialog } from './EntityDialog'
import { entityPath, semanticPath } from './words'

const matches = (named: { id: string; name?: string; description?: string }, wanted: string) =>
  [named.id, named.name ?? '', named.description ?? ''].some((text) => text.toLowerCase().includes(wanted))

/** An entity is found by what one of its things is called and by what all of them are called together. */
const entityMatches = (entity: Entity, wanted: string) =>
  matches(entity, wanted) || (entity.universalPopulation?.name ?? '').toLowerCase().includes(wanted)

/**
 * The entities there are, each under what all its things are called together, with a way to
 * find one by its ID, a name, or its description, and to define a new one. Above them is the
 * way to the graph of them all.
 */
export function SemanticList() {
  const layer = useQuery({ queryKey: semanticKeys.layer, queryFn: getSemanticLayer })
  const navigate = useNavigate()
  const [search, setSearch] = useState('')
  const [defining, setDefining] = useState(false)

  const wanted = search.trim().toLowerCase()
  const shown = (layer.data?.entities ?? []).filter((entity) => wanted === '' || entityMatches(entity, wanted))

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
          <button type="button" className="button primary small for-change" disabled={!layer.isSuccess} onClick={() => setDefining(true)}>
            <PlusIcon />
            New
          </button>
        </header>

        <label className="search">
          <SearchIcon />
          <input
            type="search"
            placeholder="Find an entity"
            aria-label="Find an entity"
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
            {layer.data.entities.length === 0 ? 'There are no entities yet.' : 'No entity has that in its ID, its name, or its description.'}
          </p>
        ) : (
          <ul className="tree">
            {shown.map((entity) => (
              <li key={entity.id}>
                <div className="tree-row" style={{ '--level': 0 } as CSSProperties}>
                  <span className="tree-toggle" />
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
                </div>
              </li>
            ))}
          </ul>
        )}
      </section>

      {layer.data && defining && (
        <EntityDialog
          layer={layer.data}
          onClose={() => setDefining(false)}
          onSaved={(id) => {
            setDefining(false)
            void navigate(entityPath(id))
          }}
        />
      )}
    </aside>
  )
}
