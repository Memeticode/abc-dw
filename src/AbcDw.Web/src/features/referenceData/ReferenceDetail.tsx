import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { ApiError } from '../../api/client'
import {
  dropReference,
  getReference,
  previewDropReference,
  queryKeys,
  shapeOf,
  type Reference,
} from '../../api/references'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { TrashIcon } from '../../components/icons'
import { DefinitionTab } from './DefinitionTab'
import { HistoryTab } from './HistoryTab'
import { ReferenceDescription } from './ReferenceDescription'
import { RowsTab } from './RowsTab'

// The definition comes first and is what the view opens on: it says what the rows are made of.
const tabs = [
  { id: 'definition', label: 'Definition' },
  { id: 'rows', label: 'Rows' },
  { id: 'history', label: 'History' },
] as const

/** The reference the address names. Opening another reference starts this view afresh. */
export function ReferenceDetail() {
  const { id = '' } = useParams()
  return <Detail key={id} id={id} />
}

function Detail({ id }: { id: string }) {
  const reference = useQuery({ queryKey: queryKeys.definition(id), queryFn: () => getReference(id) })

  if (reference.isPending) {
    return <Loading label="Loading the reference…" />
  }

  if (reference.isError) {
    return reference.error instanceof ApiError && reference.error.status === 404 ? (
      <EmptyState title="There is no such reference">
        Nothing is called <strong className="mono">{id}</strong>. It may have been deleted. Pick another
        reference on the left.
      </EmptyState>
    ) : (
      <div className="pad">
        <ErrorNote error={reference.error} onRetry={() => reference.refetch()} />
      </div>
    )
  }

  return <Loaded reference={reference.data} />
}

function Loaded({ reference }: { reference: Reference }) {
  const [searchParams] = useSearchParams()
  const [dropping, setDropping] = useState(false)
  const navigate = useNavigate()
  const queryClient = useQueryClient()

  const tab = tabs.find((candidate) => candidate.id === searchParams.get('tab'))?.id ?? 'definition'

  // The tabs remember choices that name columns, such as the sort and the filters. They
  // start afresh when the columns change, so that no choice names a column that is gone.
  const shape = shapeOf(reference)

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <h2 className="mono">{reference.id}</h2>
          <p className="muted">
            {reference.columns.length} {reference.columns.length === 1 ? 'column' : 'columns'} · keyed on{' '}
            {reference.keyColumns.join(', ')} · table <span className="mono">reference.{reference.id}</span>
          </p>
          <ReferenceDescription reference={reference} />
        </div>
        <button type="button" className="button danger" onClick={() => setDropping(true)}>
          <TrashIcon />
          Delete reference
        </button>
      </header>

      <nav className="tabs" aria-label="Views of the reference">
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

      {tab === 'definition' && <DefinitionTab key={shape} reference={reference} />}
      {tab === 'rows' && <RowsTab key={shape} reference={reference} />}
      {tab === 'history' && <HistoryTab key={shape} reference={reference} />}

      {dropping && (
        <ConfirmChangeDialog
          title={`Delete reference ${reference.id}`}
          confirmLabel="Delete reference"
          danger
          typeToConfirm={reference.id}
          preview={() => previewDropReference(reference.id)}
          apply={() => dropReference(reference.id)}
          onClose={() => setDropping(false)}
          onDone={() => {
            navigate('/reference-data')
            void queryClient.invalidateQueries({ queryKey: queryKeys.references, exact: true })
          }}
        >
          <p>
            This removes the reference together with every one of its rows and its whole history of
            changes, to its rows and to its definition. It cannot be undone.
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}
