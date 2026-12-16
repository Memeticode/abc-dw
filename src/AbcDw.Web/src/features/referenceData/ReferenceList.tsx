import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { NavLink, useNavigate } from 'react-router'
import { listReferences, queryKeys } from '../../api/references'
import { ErrorNote, Loading } from '../../components/Feedback'
import { PlusIcon, SearchIcon } from '../../components/icons'
import { NewReferenceDialog } from './NewReferenceDialog'

/** The references there are, with a way to find one by its ID or its description, and to create a new one. */
export function ReferenceList() {
  const references = useQuery({ queryKey: queryKeys.references, queryFn: listReferences })
  const [search, setSearch] = useState('')
  const [creating, setCreating] = useState(false)
  const navigate = useNavigate()

  const wanted = search.trim().toLowerCase()
  const shown = (references.data ?? []).filter(
    (reference) =>
      reference.id.toLowerCase().includes(wanted) || (reference.description ?? '').toLowerCase().includes(wanted),
  )

  return (
    <aside className="list-pane" aria-label="References">
      <header className="list-pane-header">
        <h2>References</h2>
        <button type="button" className="button primary small for-change" onClick={() => setCreating(true)}>
          <PlusIcon />
          New
        </button>
      </header>

      <label className="search">
        <SearchIcon />
        <input
          type="search"
          placeholder="Find a reference"
          aria-label="Find a reference"
          value={search}
          onChange={(event) => setSearch(event.target.value)}
        />
      </label>

      {references.isPending ? (
        <Loading label="Loading references…" />
      ) : references.isError ? (
        <div className="pad">
          <ErrorNote error={references.error} onRetry={() => references.refetch()} />
        </div>
      ) : shown.length === 0 ? (
        <p className="list-pane-empty">
          {references.data.length === 0
            ? 'There are no references yet.'
            : 'No reference has that in its ID or its description.'}
        </p>
      ) : (
        <ul className="pane-list">
          {shown.map((reference) => (
            <li key={reference.id}>
              <NavLink
                to={`/reference-data/${encodeURIComponent(reference.id)}`}
                className={({ isActive }) => (isActive ? 'active' : undefined)}
                // What a search found it by may be in its description, which pointing at it shows.
                title={reference.description ?? undefined}
              >
                {reference.id}
              </NavLink>
            </li>
          ))}
        </ul>
      )}

      {creating && (
        <NewReferenceDialog
          onClose={() => setCreating(false)}
          onCreated={(id) => {
            setCreating(false)
            navigate(`/reference-data/${encodeURIComponent(id)}`)
          }}
        />
      )}
    </aside>
  )
}
