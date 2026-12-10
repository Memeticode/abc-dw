import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { ApiError } from '../../api/client'
import { kindAndSize } from '../../api/dataKinds'
import {
  dataSourceKeys,
  getDataSource,
  getDataset,
  getDatasetRows,
  previewRemoveDataset,
  relationText,
  removeDataset,
  type Dataset,
} from '../../api/dataSources'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { ChevronLeftIcon, TrashIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { ConstraintsAndIndexes } from './ConstraintsAndIndexes'
import { PagedRows } from './PagedRows'

// The definition comes first and is what the view opens on: it says what the rows are made of.
const tabs = [
  { id: 'definition', label: 'Definition' },
  { id: 'rows', label: 'Rows' },
] as const

/** The dataset the address names. Opening another dataset starts this view afresh. */
export function DatasetDetail() {
  const { sourceId = '', datasetId = '' } = useParams()
  return <Detail key={`${sourceId}/${datasetId}`} sourceId={sourceId} id={datasetId} />
}

function Detail({ sourceId, id }: { sourceId: string; id: string }) {
  const dataset = useQuery({
    queryKey: dataSourceKeys.dataset(sourceId, id),
    queryFn: () => getDataset(sourceId, id),
  })
  const sourcePath = `/data-sources/sources/${encodeURIComponent(sourceId)}`

  if (dataset.isPending) {
    return <Loading label="Loading the dataset…" />
  }

  if (dataset.isError) {
    return dataset.error instanceof ApiError && dataset.error.status === 404 ? (
      <EmptyState title="There is no such dataset">
        The source <strong className="mono">{sourceId}</strong> has no dataset called{' '}
        <strong className="mono">{id}</strong>. It may have been removed.{' '}
        <Link to={sourcePath}>See the datasets it has.</Link>
      </EmptyState>
    ) : (
      <div className="pad">
        <ErrorNote error={dataset.error} onRetry={() => dataset.refetch()} />
      </div>
    )
  }

  return <Loaded dataset={dataset.data} sourcePath={sourcePath} />
}

function Loaded({ dataset, sourcePath }: { dataset: Dataset; sourcePath: string }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [removing, setRemoving] = useState(false)
  const [searchParams] = useSearchParams()
  const tab = tabs.find((candidate) => candidate.id === searchParams.get('tab'))?.id ?? 'definition'

  // Where the rows come from depends on the source: this database, or one on another server.
  const source = useQuery({
    queryKey: dataSourceKeys.definition(dataset.sourceId),
    queryFn: () => getDataSource(dataset.sourceId),
  })
  const linked = source.data?.connectionId != null

  const view = relationText(dataset.relation)
  const backing = relationText(dataset.backingRelation)
  const agrees = dataset.problems.length === 0

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <Link className="back-link" to={sourcePath}>
            <ChevronLeftIcon />
            {dataset.sourceId}
          </Link>
          <div className="detail-title">
            <h2 className="mono">{dataset.id}</h2>
            {agrees ? (
              <span className="badge ok">As registered</span>
            ) : (
              <span className="badge warn">No longer as registered</span>
            )}
          </div>
          <p className="muted">
            read as <span className="mono">{view}</span> · rows come from <span className="mono">{backing}</span>
            {linked && (
              <>
                {' '}
                in database <span className="mono">{source.data?.database}</span>, through connection{' '}
                <Link className="mono" to={`/data-sources/connections/${encodeURIComponent(source.data?.connectionId ?? '')}`}>
                  {source.data?.connectionId}
                </Link>
              </>
            )}{' '}
            · {dataset.columns.length} {dataset.columns.length === 1 ? 'column' : 'columns'}
          </p>
        </div>
        <button type="button" className="button danger" onClick={() => setRemoving(true)}>
          <TrashIcon />
          Remove dataset
        </button>
      </header>

      <nav className="tabs" aria-label="Views of the dataset">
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

      {tab === 'rows' && !agrees && (
        <div className="note warning tab-note" role="alert">
          <p>
            <strong>The database no longer agrees with what was registered</strong>, so the rows may not be
            readable. <Link to={{ search: '' }}>See what changed.</Link>
          </p>
        </div>
      )}
      {tab === 'rows' && (
        <PagedRows
          columns={dataset.columns}
          keyOf={(request) => dataSourceKeys.datasetRows(dataset.sourceId, dataset.id, request)}
          read={(request) => getDatasetRows(dataset.sourceId, dataset.id, request)}
          empty={
            <EmptyState title="This dataset has no rows">
              <span className="mono">{view}</span> returns none at the moment.
            </EmptyState>
          }
        />
      )}

      {tab === 'definition' && (
        <div className="detail-body">
          {!agrees && (
            <div className="note warning" role="alert">
              <p>
                <strong>The database no longer agrees with what was registered.</strong>
              </p>
              <ul>
                {dataset.problems.map((problem) => (
                  <li key={problem}>{problem}</li>
                ))}
              </ul>
              <p>
                Nothing was changed to make up for it. Put things back the way they were registered, or remove
                the dataset and register it again as the table or view is now.
              </p>
            </div>
          )}

          <Section title="Columns">
            <div className="panel">
              <table className="grid plain">
                <thead>
                  <tr>
                    <th scope="col">
                      <span className="th-label">Column</span>
                    </th>
                    <th scope="col">
                      <span className="th-label">Kind of value</span>
                    </th>
                    <th scope="col">
                      <span className="th-label">Allows null</span>
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {dataset.columns.map((column) => (
                    <tr key={column.name}>
                      <td className="mono">{column.name}</td>
                      <td>{kindAndSize(column.dataKind, column.maxLength, column.precision, column.scale)}</td>
                      <td>{column.isNullable ? 'Yes' : 'No'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>

            <p className="muted detail-note">
              The columns are as they were registered, each under the name it has in{' '}
              <span className="mono">{backing}</span>. They are what a transformation that reads{' '}
              <span className="mono">{view}</span> can rely on.
            </p>
          </Section>

          {source.isError ? (
            <ErrorNote error={source.error} onRetry={() => source.refetch()} />
          ) : (
            source.data && (
              <ConstraintsAndIndexes source={source.data} relation={dataset.backingRelation}>
                <p className="muted detail-note">
                  The constraints and indexes are those of <span className="mono">{backing}</span>
                  {linked && (
                    <>
                      {' '}
                      in database <span className="mono">{source.data.database}</span>
                    </>
                  )}
                  , which supplies the rows. They are read there as they are now, and nothing is recorded of
                  them: <span className="mono">{view}</span> is a view and has none of its own.
                </p>
              </ConstraintsAndIndexes>
            )
          )}
        </div>
      )}

      {removing && (
        <ConfirmChangeDialog
          title={`Remove dataset ${dataset.id}`}
          confirmLabel="Remove dataset"
          danger
          preview={() => previewRemoveDataset(dataset.sourceId, dataset.id)}
          apply={() => removeDataset(dataset.sourceId, dataset.id)}
          onClose={() => setRemoving(false)}
          onDone={() => {
            navigate(sourcePath)
            void queryClient.invalidateQueries({ queryKey: dataSourceKeys.definition(dataset.sourceId) })
            void queryClient.invalidateQueries({ queryKey: dataSourceKeys.all, exact: true })
          }}
        >
          <p>
            This drops the view <span className="mono">{view}</span>
            {linked && ', the linked table it reads through,'} and the record of the dataset.{' '}
            <span className="mono">{backing}</span>, which it reads, is left as it is, with every row in it.
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}
