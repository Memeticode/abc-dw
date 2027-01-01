import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState, type ReactNode } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router'
import { ApiError } from '../../api/client'
import {
  dataSourceKeys,
  directoryText,
  dropDataSource,
  getDataSourceState,
  getDataset,
  getDatasetRows,
  getSourceDescriptions,
  previewDropDataSource,
  previewSetSourceDescription,
  relationText,
  setSourceDescription,
  type DataSource,
  type Dataset,
} from '../../api/dataSources'
import { directoryKeys, getSourceFiles, getSourceLoads } from '../../api/directories'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { DescriptionPanel } from '../../components/DescriptionPanel'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { TrashIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { DatasetColumns } from './DatasetColumns'
import { DatasetDependencies } from './DatasetDependencies'
import { DatasetFilesTab, Freshness, HowFilesAreRead, LoadDialog } from './DatasetFiles'
import { CommentHistory } from './DatasetHistory'
import { DescriptionHistory } from './DescriptionHistory'
import { PagedRows } from './PagedRows'

// The definition comes first and is what the view opens on: it says which files the source
// reads, how, and what its rows are made of. Files says where each file stands, with the loads.
const tabs = [
  { id: 'definition', label: 'Definition' },
  { id: 'rows', label: 'Rows' },
  { id: 'files', label: 'Files' },
  { id: 'dependencies', label: 'Dependencies' },
  { id: 'history', label: 'History' },
] as const

/**
 * The page of a source of files. Such a source is one feed: the files of one directory that a
 * pattern takes, read one way into one table, which is its only dataset and has its ID. So the
 * source and its table are shown as one thing: what it reads and how, its rows, its files and
 * loads, what reads it, and what was done to it.
 */
export function FileSourceDetail({ source }: { source: DataSource }) {
  // The table of the source is its one dataset, of the source's own ID.
  const dataset = useQuery({
    queryKey: dataSourceKeys.dataset(source.id, source.id),
    queryFn: () => getDataset(source.id, source.id),
    retry: (count, error) => !(error instanceof ApiError && error.status === 404) && count < 2,
  })

  if (dataset.isPending) {
    return <Loading label="Loading the source…" />
  }

  if (dataset.isError) {
    return dataset.error instanceof ApiError && dataset.error.status === 404 ? (
      <MadeBefore source={source} />
    ) : (
      <div className="pad">
        <ErrorNote error={dataset.error} onRetry={() => dataset.refetch()} />
      </div>
    )
  }

  return <Loaded source={source} dataset={dataset.data} />
}

/** The source's connection and directory, as a sentence says where its files are. */
function Place({ source }: { source: DataSource }) {
  return (
    <>
      <span className={source.directory === '' ? undefined : 'mono'}>{directoryText(source.directory)}</span>
      {source.directory !== '' && ', under the directory'} of connection{' '}
      <Link className="mono" to={`/data-sources/directories/${encodeURIComponent(source.connectionId ?? '')}`}>
        {source.connectionId}
      </Link>
    </>
  )
}

function Loaded({ source, dataset }: { source: DataSource; dataset: Dataset }) {
  const queryClient = useQueryClient()
  const [dropping, setDropping] = useState(false)
  const [loading, setLoading] = useState(false)
  const [searchParams] = useSearchParams()
  const tab = tabs.find((candidate) => candidate.id === searchParams.get('tab'))?.id ?? 'definition'

  // Whether the directory can be read is asked afresh each time the source is opened.
  const state = useQuery({
    queryKey: dataSourceKeys.state(source.id),
    queryFn: () => getDataSourceState(source.id),
    staleTime: 0,
  })
  const files = useQuery({
    queryKey: directoryKeys.sourceFiles(source.id),
    queryFn: () => getSourceFiles(source.id),
    staleTime: 0,
  })
  const loads = useQuery({
    queryKey: directoryKeys.sourceLoads(source.id),
    queryFn: () => getSourceLoads(source.id),
    staleTime: 0,
  })

  const view = relationText(dataset.relation)
  const backing = relationText(dataset.backingRelation)
  const agrees = dataset.problems.length === 0

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <div className="detail-title">
            <h2 className="mono">{source.id}</h2>
            {state.isPending ? (
              <span className="badge">Checking…</span>
            ) : state.data?.reached ? (
              <span className="badge ok">Readable</span>
            ) : (
              <span className="badge danger">Not readable</span>
            )}
            {!agrees && <span className="badge warn">No longer as it was made</span>}
          </div>
          <p className="muted">
            read as <span className="mono">{view}</span> · rows are copied from the files{' '}
            <span className="mono">{files.data?.pattern ?? '…'}</span> of <Place source={source} /> ·{' '}
            {dataset.columns.length} {dataset.columns.length === 1 ? 'column' : 'columns'}
          </p>
          <p className="freshness">
            <Freshness files={files.data} loads={loads.data} />
          </p>
        </div>
        <div className="detail-actions">
          <button type="button" className="button primary for-change" onClick={() => setLoading(true)}>
            Load…
          </button>
          <button type="button" className="button danger for-change" onClick={() => setDropping(true)}>
            <TrashIcon />
            Delete source
          </button>
        </div>
      </header>

      <nav className="tabs" aria-label="Views of the source">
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

      {tab === 'rows' && (
        <PagedRows
          columns={dataset.columns}
          keyOf={(request) => dataSourceKeys.datasetRows(source.id, dataset.id, request)}
          read={(request) => getDatasetRows(source.id, dataset.id, request)}
          empty={
            <EmptyState title="This source has no rows">
              <span className="mono">{view}</span> returns none at the moment. Its rows are copied from its files
              when it is loaded: Load… at the top of the page does that.
            </EmptyState>
          }
        />
      )}

      {tab === 'files' && <DatasetFilesTab sourceId={source.id} files={files} loads={loads} />}

      {tab === 'definition' && (
        <div className="detail-body">
          {state.isError && <ErrorNote error={state.error} onRetry={() => state.refetch()} />}
          {state.data && !state.data.reached && (
            <div className="note error" role="alert">
              <p>The directory was not read. {state.data.error}</p>
              <button type="button" className="button small" onClick={() => state.refetch()}>
                Try again
              </button>
            </div>
          )}

          {!agrees && (
            <div className="note warning" role="alert">
              <p>
                <strong>The database no longer agrees with what was made for the source.</strong>
              </p>
              <ul>
                {dataset.problems.map((problem) => (
                  <li key={problem}>{problem}</li>
                ))}
              </ul>
              <p>Nothing was changed to make up for it. Put things back the way they were, or delete the source and make it again.</p>
            </div>
          )}

          {dataset.readRefusal && (
            <div className="note warning" role="alert">
              <p>
                <strong>A transformation or a validation cannot read this source.</strong>
              </p>
              <p>
                Their SQL runs as the role <span className="mono">abcdw_engineer</span>, and asked as that role the
                database answers: {dataset.readRefusal}
              </p>
            </div>
          )}

          <DescriptionPanel
            subject={source.id}
            noun="source"
            description={source.description}
            placeholder="What the files hold and what they are for."
            keptIn="It is kept in AbcDw, with every revision of it."
            whyIsKeptIn="the history of the source"
            preview={(description) => previewSetSourceDescription(source.id, description)}
            apply={(description, why) => setSourceDescription(source.id, description, why)}
            onDone={() => {
              void queryClient.invalidateQueries({ queryKey: dataSourceKeys.definition(source.id) })
              void queryClient.invalidateQueries({ queryKey: dataSourceKeys.descriptions(source.id) })
              // The tree finds sources by their descriptions too.
              void queryClient.invalidateQueries({ queryKey: dataSourceKeys.all, exact: true })
            }}
          />

          <DatasetColumns
            dataset={dataset}
            view={view}
            backing={backing}
            notes={{
              _source_file: 'Added by AbcDw: the name of the file the row was copied from.',
              _loaded_at: 'Added by AbcDw: when the load that copied the row started.',
            }}
          />

          <HowFilesAreRead sourceId={source.id} directory={source.directory ?? ''} files={files} />
        </div>
      )}

      {tab === 'dependencies' && <DatasetDependencies dataset={dataset} />}

      {tab === 'history' && (
        <div className="detail-body">
          <Section title="Description">
            <DescriptionHistory
              queryKey={dataSourceKeys.descriptions(source.id)}
              read={() => getSourceDescriptions(source.id)}
              noun="source"
            />
          </Section>
          <Section title="Column comments">
            <CommentHistory dataset={dataset} />
          </Section>
        </div>
      )}

      {dropping && (
        <DeleteDialog source={source} onClose={() => setDropping(false)}>
          <p>
            This drops the view <span className="mono">{view}</span>, the table its rows were copied into, with every
            row in it, and the record of the source, with its description, the user comments on its columns, their
            history, and the list of its loads. It is refused while a view in the database reads it. The files are
            left as they are, and a source can be made of them again.
          </p>
        </DeleteDialog>
      )}

      {loading && <LoadDialog sourceId={source.id} files={files.data} onClose={() => setLoading(false)} />}
    </div>
  )
}

/** Asks whether the source is to be deleted, shows what that would do, and does it. */
function DeleteDialog({ source, onClose, children }: { source: DataSource; onClose: () => void; children: ReactNode }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  return (
    <ConfirmChangeDialog
      title={`Delete source ${source.id}`}
      confirmLabel="Delete source"
      danger
      preview={() => previewDropDataSource(source.id)}
      apply={() => dropDataSource(source.id)}
      onClose={onClose}
      onDone={() => {
        navigate('/data-sources')
        void queryClient.invalidateQueries({ queryKey: dataSourceKeys.all, exact: true })
        void queryClient.invalidateQueries({ queryKey: directoryKeys.connection(source.connectionId ?? '') })
      }}
    >
      {children}
    </ConfirmChangeDialog>
  )
}

/**
 * A source that was made when a directory was a source and its files were datasets under it.
 * It has no table of its own ID, so there is nothing here to load. It can be deleted, and a
 * source made for each kind of file it read.
 */
function MadeBefore({ source }: { source: DataSource }) {
  const [dropping, setDropping] = useState(false)
  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <div className="detail-title">
            <h2 className="mono">{source.id}</h2>
            <span className="badge warn">Made the earlier way</span>
          </div>
          <p className="muted">
            the files of <Place source={source} />
          </p>
        </div>
        <div className="detail-actions">
          <button type="button" className="button danger for-change" onClick={() => setDropping(true)}>
            <TrashIcon />
            Delete source
          </button>
        </div>
      </header>
      <div className="detail-body">
        <div className="note warning" role="alert">
          <p>
            <strong>This source was made before a source of files became one feed.</strong> Then a directory was a
            source and each kind of file in it a dataset under it. Now each kind of file is a source of its own,
            with one table of the source&rsquo;s ID, so this one has nothing that can be loaded.
          </p>
          <p>
            Delete it, and make a source for each kind of file it read
            {source.datasets.length > 0 && (
              <>
                {' '}
                (<span className="mono">{source.datasets.map((dataset) => dataset.id).join(', ')}</span>)
              </>
            )}
            . The files are left as they are.
          </p>
        </div>
      </div>
      {dropping && (
        <DeleteDialog source={source} onClose={() => setDropping(false)}>
          <p>
            This drops the source with every table its files were copied into, with every row in them, and what was
            recorded of them. It is refused while a view in the database reads one of them. The files are left as
            they are.
          </p>
        </DeleteDialog>
      )}
    </div>
  )
}
