import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { ApiError } from '../../api/client'
import { getObject, ontologyKeys, type OntologyObject } from '../../api/ontology'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { TrashIcon } from '../../components/icons'
import { when } from '../dataTransformation/runText'
import { ObjectDefinition } from './ObjectDefinition'
import { ObjectHistory } from './ObjectHistory'
import { kindWord, membershipMeaning, ruleKindLabel } from './ontologyText'
import { changePathOf, graphPathOf, registerAgainPathOf } from './paths'
import { RemoveObjectDialog } from './RemoveObjectDialog'

const tabs = [
  { id: 'definition', label: 'Definition' },
  { id: 'history', label: 'History' },
] as const

/** The object the address names, whatever its kind. Opening another one starts this view afresh. */
export function ObjectDetail() {
  const { id = '' } = useParams()
  return <Detail key={id} id={id} />
}

function Detail({ id }: { id: string }) {
  const object = useQuery({ queryKey: ontologyKeys.one(id), queryFn: () => getObject(id) })

  if (object.isPending) {
    return <Loading label="Loading the object…" />
  }

  if (object.isError) {
    return object.error instanceof ApiError && object.error.status === 404 ? (
      <EmptyState title="There is no such object">
        The ontology has no object <strong className="mono">{id}</strong>, and never had one.
      </EmptyState>
    ) : (
      <div className="pad">
        <ErrorNote error={object.error} onRetry={() => object.refetch()} />
      </div>
    )
  }

  return <Loaded object={object.data} />
}

function Loaded({ object }: { object: OntologyObject }) {
  const navigate = useNavigate()
  const [removing, setRemoving] = useState(false)
  const [searchParams] = useSearchParams()
  const tab = tabs.find((candidate) => candidate.id === searchParams.get('tab'))?.id ?? 'definition'

  const { definition } = object
  const { id, kind } = definition
  const removed = object.removedAt !== null

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <div className="detail-title">
            <h2 className="mono">{id}</h2>
            <span className="badge">{kind}</span>
            {definition.membership !== null && (
              <span className="badge" title={membershipMeaning[definition.membership]}>
                {definition.membership}
              </span>
            )}
            {definition.ruleKind !== null && <span className="badge">{ruleKindLabel[definition.ruleKind]}</span>}
            {removed && <span className="badge event-deleted">Removed</span>}
          </div>
          <p className="muted">
            {definition.name} · revision {object.revision} ·{' '}
            {removed
              ? `removed ${when(object.removedAt)}${object.removedBy ? ` by ${object.removedBy}` : ''}`
              : `${object.revision === 1 ? 'registered' : 'last changed'} ${when(object.changedAt)}${object.changedBy ? ` by ${object.changedBy}` : ''}`}
          </p>
        </div>
        <div className="detail-actions">
          {removed ? (
            <Link className="button primary" to={registerAgainPathOf(kind, id)}>
              Register again
            </Link>
          ) : (
            <>
              <Link className="button" to={graphPathOf(id)}>
                Show in the graph
              </Link>
              <Link className="button" to={changePathOf(id)}>
                Change
              </Link>
              <button type="button" className="button danger" onClick={() => setRemoving(true)}>
                <TrashIcon />
                Remove
              </button>
            </>
          )}
        </div>
      </header>

      <nav className="tabs" aria-label={`Views of the ${kindWord[kind]}`}>
        {tabs.map((candidate) => (
          <Link
            key={candidate.id}
            to={{ search: candidate.id === 'definition' ? '' : `?tab=${candidate.id}` }}
            className={candidate.id === tab ? 'active' : undefined}
            aria-current={candidate.id === tab ? 'page' : undefined}
          >
            {candidate.label}
          </Link>
        ))}
      </nav>

      {tab === 'definition' && <ObjectDefinition object={object} />}
      {tab === 'history' && <ObjectHistory object={object} />}

      {removing && (
        <RemoveObjectDialog
          object={object}
          onClose={() => setRemoving(false)}
          // It keeps its page, which says from now on that it was removed.
          onDone={() => {
            setRemoving(false)
            void navigate({ search: '' })
          }}
        />
      )}
    </div>
  )
}
