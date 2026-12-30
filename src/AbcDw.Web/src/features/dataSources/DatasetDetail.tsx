import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { ApiError } from '../../api/client'
import {
  dataSourceKeys,
  getDataSource,
  getDataset,
  getDatasetRows,
  previewRemoveDataset,
  previewSetDatasetDescription,
  relationText,
  removeDataset,
  setDatasetDescription,
  type Dataset,
} from '../../api/dataSources'
import { directoryKeys, getDatasetFiles, getDatasetLoads } from '../../api/directories'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { DescriptionPanel } from '../../components/DescriptionPanel'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { ChevronLeftIcon, TrashIcon } from '../../components/icons'
import { ConstraintsAndIndexes } from './ConstraintsAndIndexes'
import { DatasetColumns } from './DatasetColumns'
import { DatasetDependencies } from './DatasetDependencies'
import { DatasetFilesTab, Freshness, HowFilesAreRead, LoadDialog } from './DatasetFiles'
import { DatasetHistory } from './DatasetHistory'
import { PagedRows } from './PagedRows'

// The definition comes first and is what the view opens on: it says what the rows are made of.
// Files is there for a dataset of files only, whose rows are a copy of what its files held.
const tabs = [
  { id: 'definition', label: 'Definition' },
  { id: 'rows', label: 'Rows' },
  { id: 'files', label: 'Files' },
  { id: 'dependencies', label: 'Dependencies' },
  { id: 'history', label: 'History' },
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
  const linked = source.data?.type === 'LinkedDatabase'
  const ofFiles = source.data?.type === 'Directory'

  // What only a dataset of files has: its files as they are now, and the loads that copied them.
  const [loading, setLoading] = useState(false)
  const files = useQuery({
    queryKey: directoryKeys.datasetFiles(dataset.sourceId, dataset.id),
    queryFn: () => getDatasetFiles(dataset.sourceId, dataset.id),
    staleTime: 0,
    enabled: ofFiles,
  })
  const loads = useQuery({
    queryKey: directoryKeys.datasetLoads(dataset.sourceId, dataset.id),
    queryFn: () => getDatasetLoads(dataset.sourceId, dataset.id),
    staleTime: 0,
    enabled: ofFiles,
  })
  const shownTabs = tabs.filter((candidate) => ofFiles || candidate.id !== 'files')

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
            read as <span className="mono">{view}</span> ·{' '}
            {ofFiles ? (
              <>
                rows are copied from the files{' '}
                <span className="mono">{files.data?.pattern ?? '…'}</span> of source{' '}
                <span className="mono">{dataset.sourceId}</span>
              </>
            ) : (
              <>
                rows come from <span className="mono">{backing}</span>
              </>
            )}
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
          {ofFiles && (
            <p className="freshness">
              <Freshness files={files.data} loads={loads.data} />
            </p>
          )}
        </div>
        <div className="detail-actions">
          {ofFiles && (
            <button type="button" className="button primary for-change" onClick={() => setLoading(true)}>
              Load…
            </button>
          )}
          <button type="button" className="button danger for-change" onClick={() => setRemoving(true)}>
            <TrashIcon />
            Remove dataset
          </button>
        </div>
      </header>

      <nav className="tabs" aria-label="Views of the dataset">
        {shownTabs.map((candidate) => (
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
              {ofFiles && ' Its rows are copied from its files when it is loaded: Load… at the top of the page does that.'}
            </EmptyState>
          }
        />
      )}

      {tab === 'files' && ofFiles && <DatasetFilesTab files={files} loads={loads} />}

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

          {dataset.readRefusal && (
            <div className="note warning" role="alert">
              <p>
                <strong>A transformation or a validation cannot read this dataset.</strong>
              </p>
              <p>
                Their SQL runs as the role <span className="mono">abcdw_engineer</span>, and asked as that role
                the database answers: {dataset.readRefusal}
              </p>
              <p>
                The dataset is as it was registered, and its rows can be looked at here, which AbcDw does as the
                login it connects with. For SQL to read it, whoever administers the database has to let the role{' '}
                <span className="mono">abcdw_consumer</span> read what the dataset reads.
              </p>
            </div>
          )}

          <DescriptionPanel
            subject={dataset.id}
            noun="dataset"
            description={dataset.description}
            placeholder="What the dataset holds and what it is for."
            keptIn="It is kept in AbcDw, with every revision of it."
            whyIsKeptIn="the history of the dataset"
            source={{
              comment: dataset.sourceComment,
              keptWith: linked && source.data ? `${backing} in database ${source.data.database}` : backing,
            }}
            preview={(description) => previewSetDatasetDescription(dataset.sourceId, dataset.id, description)}
            apply={(description, why) => setDatasetDescription(dataset.sourceId, dataset.id, description, why)}
            onDone={() => {
              // The dataset, its history, and the list of the source's datasets, which shows it.
              void queryClient.invalidateQueries({ queryKey: dataSourceKeys.source(dataset.sourceId) })
              // The tree finds datasets by their descriptions too.
              void queryClient.invalidateQueries({ queryKey: dataSourceKeys.all, exact: true })
            }}
          />

          <DatasetColumns
            dataset={dataset}
            view={view}
            backing={backing}
            notes={
              ofFiles
                ? {
                    _source_file: 'Added by AbcDw: the name of the file the row was copied from.',
                    _loaded_at: 'Added by AbcDw: when the load that copied the row started.',
                  }
                : undefined
            }
          />

          {source.isError ? (
            <ErrorNote error={source.error} onRetry={() => source.refetch()} />
          ) : ofFiles ? (
            <HowFilesAreRead files={files} />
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

      {tab === 'dependencies' && <DatasetDependencies dataset={dataset} />}

      {tab === 'history' && <DatasetHistory dataset={dataset} />}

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
          {ofFiles ? (
            <p>
              This drops the view <span className="mono">{view}</span>, the table its rows were copied into, with
              every row in it, and the record of the dataset, with its description, the user comments on its
              columns, their history, and the list of its loads. The files are left as they are, and can be
              registered again.
            </p>
          ) : (
            <p>
              This drops the view <span className="mono">{view}</span>
              {linked && ', the linked table it reads through,'} and the record of the dataset, with its description, the
              user comments on its columns, and their history. <span className="mono">{backing}</span>, which it reads, is left as it
              is, with every row in it.
            </p>
          )}
        </ConfirmChangeDialog>
      )}

      {loading && (
        <LoadDialog
          sourceId={dataset.sourceId}
          datasetId={dataset.id}
          files={files.data}
          onClose={() => setLoading(false)}
        />
      )}
    </div>
  )
}
