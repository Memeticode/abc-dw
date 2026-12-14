import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { Link, NavLink } from 'react-router'
import {
  listDomains,
  listObjects,
  listTags,
  ontologyKeys,
  type OntologyListItem,
  type OntologyObjectKind,
  type OntologyQuery,
} from '../../api/ontology'
import { ErrorNote, Loading } from '../../components/Feedback'
import { ChevronRightIcon, FolderIcon, HierarchyIcon, PlusIcon, SearchIcon } from '../../components/icons'
import { useDebounced } from '../../components/useDebounced'
import { kindHeading, kinds, kindWord, matchLabel } from './ontologyText'
import { domainsPath, graphPath, newPathOf, objectPathOf } from './paths'

interface OntologyListProps {
  /** The knowledge domain the lists are narrowed to, or null when they are not. */
  domain: string | null
  onDomain: (domain: string | null) => void
}

/**
 * What the feature holds. At the top a field that searches all of it, by words in the IDs, the
 * names, the statements, the tags, the knowledge domains, and the documentation, and the
 * choices that narrow it to a knowledge domain or a tag. Under that the populations, the
 * relations, and the rules, each a list that opens and closes and has a way to define a new
 * one. Knowledge Domains and Graph show nothing here: each opens its view beside the lists.
 */
export function OntologyList({ domain, onDomain }: OntologyListProps) {
  const [search, setSearch] = useState('')
  const [tag, setTag] = useState<string | null>(null)
  const [withRemoved, setWithRemoved] = useState(false)

  // The server is asked when the typing pauses.
  const words = useDebounced(search.trim(), 250)
  const query: OntologyQuery = {
    search: words === '' ? undefined : words,
    domain: domain ?? undefined,
    tag: tag ?? undefined,
    removed: withRemoved ? true : undefined,
  }
  const objects = useQuery({
    queryKey: ontologyKeys.list(query),
    queryFn: () => listObjects(query),
    // What was found before stays in sight until the next answer is there.
    placeholderData: keepPreviousData,
  })
  const domains = useQuery({ queryKey: ontologyKeys.domains, queryFn: listDomains })
  const tags = useQuery({ queryKey: ontologyKeys.tags, queryFn: listTags })

  const narrowed = words !== '' || domain !== null || tag !== null
  const showEverything = () => {
    setSearch('')
    setTag(null)
    onDomain(null)
  }

  // A choice is offered while there is something to choose, and while it is in force, so that what is chosen can be seen.
  const domainChoices = domains.data ?? []
  const tagChoices = tags.data ?? []
  const offersDomains = domainChoices.length > 0 || domain !== null
  const offersTags = tagChoices.length > 0 || tag !== null

  return (
    <aside className="list-pane" aria-label="Ontology">
      <div className="list-pane-top">
        <label className="search">
          <SearchIcon />
          <input
            type="search"
            placeholder="Search the ontology"
            aria-label="Search the ontology"
            value={search}
            onChange={(event) => setSearch(event.target.value)}
          />
        </label>
        {(offersDomains || offersTags) && (
          <div className="list-filters">
            {offersDomains && (
              <select
                aria-label="Show only what is filed under one knowledge domain"
                className={domain === null ? undefined : 'chosen'}
                value={domain ?? ''}
                onChange={(event) => onDomain(event.target.value === '' ? null : event.target.value)}
              >
                <option value="">Any knowledge domain</option>
                {/* A domain that is chosen and is no longer there stays, so that the choice can be seen and undone. */}
                {domain !== null && !domainChoices.some((each) => each.id === domain) && <option value={domain}>{domain}</option>}
                {domainChoices.map((each) => (
                  <option key={each.id} value={each.id}>
                    {each.name} ({each.objects})
                  </option>
                ))}
              </select>
            )}
            {offersTags && (
              <select
                aria-label="Show only what has one tag"
                className={tag === null ? undefined : 'chosen'}
                value={tag ?? ''}
                onChange={(event) => setTag(event.target.value === '' ? null : event.target.value)}
              >
                <option value="">Any tag</option>
                {tag !== null && !tagChoices.some((each) => each.tag === tag) && <option value={tag}>{tag}</option>}
                {tagChoices.map((each) => (
                  <option key={each.tag} value={each.tag}>
                    {each.tag} ({each.objects})
                  </option>
                ))}
              </select>
            )}
          </div>
        )}
        <div className="list-options">
          <label className="check-field list-option">
            <input type="checkbox" checked={withRemoved} onChange={(event) => setWithRemoved(event.target.checked)} />
            Show what was removed
          </label>
          {/* Lists that are narrowed say so, with the way back to all of it. */}
          {narrowed && (
            <button type="button" className="link-button" onClick={showEverything}>
              Show everything
            </button>
          )}
        </div>
      </div>

      {objects.isPending ? (
        <Loading label="Loading the ontology…" />
      ) : objects.isError ? (
        <div className="pad">
          <ErrorNote error={objects.error} onRetry={() => objects.refetch()} />
        </div>
      ) : (
        kinds.map((kind) => (
          <KindSection
            key={kind}
            kind={kind}
            items={objects.data.items.filter((each) => each.kind === kind)}
            narrowed={narrowed}
          />
        ))
      )}

      <h2 className="list-pane-section">
        <NavLink to={domainsPath} className={({ isActive }) => (isActive ? 'active list-pane-heading' : 'list-pane-heading')}>
          <span className="tree-toggle">
            <FolderIcon />
          </span>
          Knowledge Domains
        </NavLink>
      </h2>

      <h2 className="list-pane-section">
        <NavLink to={graphPath} className={({ isActive }) => (isActive ? 'active list-pane-heading' : 'list-pane-heading')}>
          <span className="tree-toggle">
            <HierarchyIcon />
          </span>
          Graph
        </NavLink>
      </h2>
    </aside>
  )
}

/**
 * What a search found an object by, when its ID does not show it: its name, what one member of
 * a population is called, or the words around what was found.
 */
function foundBy(item: OntologyListItem): string | null {
  if (item.match === null) return null
  if (item.match === 'Name') return item.name
  if (item.match === 'SingularName') return item.singularName ?? matchLabel[item.match]
  return item.excerpt ?? matchLabel[item.match]
}

interface KindSectionProps {
  kind: OntologyObjectKind
  /** The objects of the kind that are listed, the plainest finds first. */
  items: OntologyListItem[]
  /** Whether the lists are narrowed, by words or by a choice. */
  narrowed: boolean
}

/** The objects of one kind, under a heading that opens and closes them and says how many there are. */
function KindSection({ kind, items, narrowed }: KindSectionProps) {
  const listId = useId()
  const [open, setOpen] = useState(true)

  return (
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
            {kindHeading[kind]}
            <span className="count">{items.length.toLocaleString()}</span>
          </button>
        </h2>
        <Link className="button small" to={newPathOf(kind)} aria-label={`New ${kindWord[kind]}`}>
          <PlusIcon />
          New
        </Link>
      </header>

      <div id={listId} className="list-pane-section-body" hidden={!open}>
        {items.length === 0 ? (
          <div className="list-pane-empty">
            <p>{narrowed ? `No ${kindWord[kind]} was found.` : `There are no ${kindHeading[kind].toLowerCase()} yet.`}</p>
          </div>
        ) : (
          <ul className="pane-list">
            {items.map((each) => {
              const found = foundBy(each)
              return (
                <li key={each.id}>
                  <NavLink
                    to={objectPathOf(each.id)}
                    className={({ isActive }) => (isActive ? 'active ontology-item' : 'ontology-item')}
                    title={each.name}
                  >
                    <span className="item-body">
                      <span className="mono">{each.id}</span>
                      {each.removedAt !== null && <span className="badge event-deleted">Removed</span>}
                    </span>
                    {found !== null && <span className="item-found">{found}</span>}
                  </NavLink>
                </li>
              )
            })}
          </ul>
        )}
      </div>
    </section>
  )
}
