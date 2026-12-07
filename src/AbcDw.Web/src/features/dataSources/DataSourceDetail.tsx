import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router'
import { ApiError } from '../../api/client'
import {
  dataSourceKeys,
  dropDataSource,
  getDataSource,
  previewDropDataSource,
  previewRegisterDataset,
  registerDataset,
  relationText,
  type DataSource,
  type RegisterDatasetRequest,
} from '../../api/dataSources'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { PlusIcon, TrashIcon } from '../../components/icons'
import { RegisterDatasetDialog } from './RegisterDatasetDialog'

/** The data source the address names. Opening another data source starts this view afresh. */
export function DataSourceDetail() {
  const { sourceId = '' } = useParams()
  return <Detail key={sourceId} id={sourceId} />
}

function Detail({ id }: { id: string }) {
  const source = useQuery({ queryKey: dataSourceKeys.definition(id), queryFn: () => getDataSource(id) })

  if (source.isPending) {
    return <Loading label="Loading the data source…" />
  }

  if (source.isError) {
    return source.error instanceof ApiError && source.error.status === 404 ? (
      <EmptyState title="There is no such data source">
        Nothing is called <strong className="mono">{id}</strong>. It may have been deleted. Pick another data
        source on the left.
      </EmptyState>
    ) : (
      <div className="pad">
        <ErrorNote error={source.error} onRetry={() => source.refetch()} />
      </div>
    )
  }

  return <Loaded source={source.data} />
}

function Loaded({ source }: { source: DataSource }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [dropping, setDropping] = useState(false)

  // The form for registering a dataset stays open under the confirmation, so that a dataset
  // that cannot be registered can be put right without choosing its columns again.
  const [registering, setRegistering] = useState(false)
  const [request, setRequest] = useState<RegisterDatasetRequest | null>(null)

  const hasDatasets = source.datasets.length > 0
  const path = `/data-sources/${encodeURIComponent(source.id)}`

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <h2 className="mono">{source.id}</h2>
          <p className="muted">
            {source.datasets.length} {source.datasets.length === 1 ? 'dataset' : 'datasets'} · schema{' '}
            <span className="mono">{source.schema}</span> · from tables and views in this database
          </p>
        </div>
        <div className="detail-actions">
          <button type="button" className="button primary" onClick={() => setRegistering(true)}>
            <PlusIcon />
            Register dataset
          </button>
          <button
            type="button"
            className="button danger"
            disabled={hasDatasets}
            title={hasDatasets ? 'A data source can be deleted once its datasets are removed' : undefined}
            onClick={() => setDropping(true)}
          >
            <TrashIcon />
            Delete data source
          </button>
        </div>
      </header>

      <div className="detail-body">
        {hasDatasets ? (
          <div className="panel">
            <table className="grid plain">
              <thead>
                <tr>
                  <th scope="col">
                    <span className="th-label">Dataset</span>
                  </th>
                  <th scope="col">
                    <span className="th-label">Read as</span>
                  </th>
                  <th scope="col">
                    <span className="th-label">Rows come from</span>
                  </th>
                  <th scope="col" className="num">
                    <span className="th-label">Columns</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {source.datasets.map((dataset) => (
                  <tr key={dataset.id}>
                    <td className="mono">
                      <Link to={`${path}/datasets/${encodeURIComponent(dataset.id)}`}>{dataset.id}</Link>
                    </td>
                    <td className="mono">{relationText(dataset.relation)}</td>
                    <td className="mono">{relationText(dataset.backingRelation)}</td>
                    <td className="num">{dataset.columnCount}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : (
          <EmptyState title="No datasets yet">
            Register a table or view that is already in this database. Transformations then read it from the
            schema <span className="mono">{source.schema}</span>, under the ID you give it. No rows are copied.
          </EmptyState>
        )}
      </div>

      {registering && (
        <RegisterDatasetDialog source={source} onClose={() => setRegistering(false)} onReview={setRequest} />
      )}

      {request && (
        <ConfirmChangeDialog
          title={`Register dataset ${request.id}`}
          confirmLabel="Register dataset"
          preview={() => previewRegisterDataset(source.id, request)}
          apply={() => registerDataset(source.id, request)}
          onClose={() => setRequest(null)}
          onDone={() => {
            setRequest(null)
            setRegistering(false)
            // A dataset of this ID that was read before it was removed is not this one.
            void queryClient.resetQueries({ queryKey: dataSourceKeys.dataset(source.id, request.id) })
            void queryClient.invalidateQueries({ queryKey: dataSourceKeys.source(source.id) })
            void queryClient.invalidateQueries({ queryKey: dataSourceKeys.all, exact: true })
          }}
        >
          <p>
            The dataset is recorded, and a view named{' '}
            <span className="mono">
              {source.schema}.{request.id}
            </span>{' '}
            is created over <span className="mono">{relationText(request.backingRelation)}</span>. No rows are
            copied, and <span className="mono">{relationText(request.backingRelation)}</span> is left as it is.
          </p>
        </ConfirmChangeDialog>
      )}

      {dropping && (
        <ConfirmChangeDialog
          title={`Delete data source ${source.id}`}
          confirmLabel="Delete data source"
          danger
          preview={() => previewDropDataSource(source.id)}
          apply={() => dropDataSource(source.id)}
          onClose={() => setDropping(false)}
          onDone={() => {
            navigate('/data-sources')
            void queryClient.invalidateQueries({ queryKey: dataSourceKeys.all, exact: true })
          }}
        >
          <p>
            This removes the record of the data source and its schema,{' '}
            <span className="mono">{source.schema}</span>. It has no datasets, so nothing reads from it.
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}
