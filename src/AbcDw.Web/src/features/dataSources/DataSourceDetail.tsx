import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useLocation, useNavigate, useParams, useSearchParams } from 'react-router'
import { ApiError } from '../../api/client'
import {
  dataSourceKeys,
  directoryText,
  dropDataSource,
  getDataSource,
  getDataSourceState,
  getSourceDescriptions,
  previewDropDataSource,
  previewRegisterDataset,
  previewSetSourceDescription,
  registerDataset,
  relationText,
  setSourceDescription,
  type DataSource,
  type RegisterDatasetRequest,
  type RelationName,
} from '../../api/dataSources'
import {
  directoryKeys,
  listSourceFiles,
  previewRegisterFileDataset,
  registerFileDataset,
  type RegisterFileDatasetRequest,
} from '../../api/directories'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { DescriptionPanel } from '../../components/DescriptionPanel'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { PlusIcon, TrashIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { DescriptionHistory } from './DescriptionHistory'
import { fileGroups, formatMoment, sizeText } from './files'
import { RegisterDatasetDialog } from './RegisterDatasetDialog'
import { RegisterFilesDialog } from './RegisterFilesDialog'
import { RegisterManyDialog } from './RegisterManyDialog'
import { SourceDependencies } from './SourceDependencies'
import { SourceDiagram } from './SourceDiagram'

// The datasets come first and are what the view opens on, with what the source is for above them.
const tabs = [
  { id: 'datasets', label: 'Datasets' },
  { id: 'diagram', label: 'Diagram' },
  { id: 'dependencies', label: 'Dependencies' },
  { id: 'history', label: 'History' },
] as const

/** The source the address names. Opening another source starts this view afresh. */
export function DataSourceDetail() {
  const { sourceId = '' } = useParams()
  return <Detail key={sourceId} id={sourceId} />
}

function Detail({ id }: { id: string }) {
  const source = useQuery({ queryKey: dataSourceKeys.definition(id), queryFn: () => getDataSource(id) })

  if (source.isPending) {
    return <Loading label="Loading the source…" />
  }

  if (source.isError) {
    return source.error instanceof ApiError && source.error.status === 404 ? (
      <EmptyState title="There is no such source">
        Nothing is called <strong className="mono">{id}</strong>. It may have been deleted. Pick another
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
  const [searchParams] = useSearchParams()
  const tab = tabs.find((candidate) => candidate.id === searchParams.get('tab'))?.id ?? 'datasets'

  // The form for registering a dataset stays open under the confirmation, so that a dataset
  // that cannot be registered can be put right without choosing its columns again.
  const [registering, setRegistering] = useState(false)
  const [registeringMany, setRegisteringMany] = useState(false)
  const [request, setRequest] = useState<RegisterDatasetRequest | null>(null)

  // A table or view that was picked in the tree on the left comes with the address, apart
  // from its text, and opens the form with it. Closing the form lets go of it.
  const location = useLocation()
  const picked = (location.state as { register?: RelationName } | null)?.register
  const closeRegistering = () => {
    setRegistering(false)
    if (picked) {
      navigate(location.pathname, { replace: true, state: null })
    }
  }

  const hasDatasets = source.datasets.length > 0
  const path = `/data-sources/sources/${encodeURIComponent(source.id)}`
  const linked = source.type === 'LinkedDatabase'
  const isDirectory = source.type === 'Directory'

  // Whether the database of a linked source answers, or the directory of a source that is one
  // can be read, is asked afresh each time the source is opened, apart from what was recorded,
  // so the page does not wait for a server that is slow.
  const state = useQuery({
    queryKey: dataSourceKeys.state(source.id),
    queryFn: () => getDataSourceState(source.id),
    staleTime: 0,
    enabled: linked || isDirectory,
  })

  // The files of a directory are what its datasets are made of. They are listed as they are now.
  const files = useQuery({
    queryKey: directoryKeys.files(source.id),
    queryFn: () => listSourceFiles(source.id),
    staleTime: 0,
    enabled: isDirectory,
  })

  // The form for registering files, with the files it was opened for when it was opened for some,
  // and the dataset that was asked for and has yet to be confirmed.
  const pickedFiles = (location.state as { registerFiles?: { file: string; pattern: string } } | null)?.registerFiles
  const [registeringFiles, setRegisteringFiles] = useState<{ file: string; pattern: string } | true | null>(null)
  const [fileRequest, setFileRequest] = useState<RegisterFileDatasetRequest | null>(null)
  const closeRegisteringFiles = () => {
    setRegisteringFiles(null)
    if (pickedFiles) {
      navigate(location.pathname, { replace: true, state: null })
    }
  }

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <div className="detail-title">
            <h2 className="mono">{source.id}</h2>
            {linked &&
              (state.isPending ? (
                <span className="badge">Checking…</span>
              ) : state.data?.reached ? (
                <span className="badge ok">Reachable</span>
              ) : (
                <span className="badge danger">Not reachable</span>
              ))}
            {isDirectory &&
              (state.isPending ? (
                <span className="badge">Checking…</span>
              ) : state.data?.reached ? (
                <span className="badge ok">Readable</span>
              ) : (
                <span className="badge danger">Not readable</span>
              ))}
          </div>
          <p className="muted">
            {source.datasets.length} {source.datasets.length === 1 ? 'dataset' : 'datasets'} · schema{' '}
            <span className="mono">{source.schema}</span> ·{' '}
            {isDirectory ? (
              <>
                from the files of{' '}
                <span className={source.directory === '' ? undefined : 'mono'}>{directoryText(source.directory)}</span>
                {source.directory !== '' && ', under the directory'} of connection{' '}
                <Link className="mono" to={`/data-sources/directories/${encodeURIComponent(source.connectionId ?? '')}`}>
                  {source.connectionId}
                </Link>
              </>
            ) : linked ? (
              <>
                from database <span className="mono">{source.database}</span>, through connection{' '}
                <Link className="mono" to={`/data-sources/connections/${encodeURIComponent(source.connectionId ?? '')}`}>
                  {source.connectionId}
                </Link>
              </>
            ) : (
              'from tables and views in this database'
            )}
          </p>
        </div>
        <div className="detail-actions">
          {isDirectory ? (
            <button type="button" className="button primary for-change" onClick={() => setRegisteringFiles(true)}>
              <PlusIcon />
              Register files
            </button>
          ) : (
            <>
              <button type="button" className="button primary for-change" onClick={() => setRegistering(true)}>
                <PlusIcon />
                Register dataset
              </button>
              <button type="button" className="button for-change" onClick={() => setRegisteringMany(true)}>
                Register several
              </button>
            </>
          )}
          <button
            type="button"
            className="button danger for-change"
            disabled={hasDatasets}
            title={hasDatasets ? 'A source can be deleted once its datasets are removed' : undefined}
            onClick={() => setDropping(true)}
          >
            <TrashIcon />
            Delete source
          </button>
        </div>
      </header>

      <nav className="tabs" aria-label="Views of the source">
        {/* Files have no keys to draw lines by, so a directory has no diagram. */}
        {tabs
          .filter((candidate) => !(isDirectory && candidate.id === 'diagram'))
          .map((candidate) => (
          <Link
            key={candidate.id}
            to={{ search: candidate.id === 'datasets' ? '' : `?tab=${candidate.id}` }}
            className={candidate.id === tab ? 'active' : undefined}
            aria-current={candidate.id === tab ? 'page' : undefined}
          >
            {candidate.label}
          </Link>
        ))}
      </nav>

      {tab === 'diagram' && <SourceDiagram source={source} />}

      {tab === 'dependencies' && <SourceDependencies source={source} />}

      {tab === 'history' && (
        <div className="detail-body">
          <Section title="Description">
            <DescriptionHistory
              queryKey={dataSourceKeys.descriptions(source.id)}
              read={() => getSourceDescriptions(source.id)}
              noun="source"
            />
          </Section>
        </div>
      )}

      {tab === 'datasets' && (
        <div className="detail-body">
          {state.isError && <ErrorNote error={state.error} onRetry={() => state.refetch()} />}
          {state.data && !state.data.reached && (
            <div className="note error" role="alert">
              <p>
                {isDirectory ? (
                  'The directory was not read.'
                ) : (
                  <>
                    The database <span className="mono">{source.database}</span> was not reached.
                  </>
                )}{' '}
                {state.data.error}
              </p>
              <button type="button" className="button small" onClick={() => state.refetch()}>
                Try again
              </button>
            </div>
          )}
          {state.data && state.data.problems.length > 0 && (
            <div className="note warning" role="alert">
              <p>
                <strong>The database no longer agrees with what was recorded.</strong>
              </p>
              <ul>
                {state.data.problems.map((problem) => (
                  <li key={problem}>{problem}</li>
                ))}
              </ul>
              <p>Nothing was changed to make up for it. Changing the connection sets the source's link again.</p>
            </div>
          )}

          <DescriptionPanel
            subject={source.id}
            noun="source"
            description={source.description}
            placeholder="What the source is and what it holds."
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
                        <Link to={`${path}/datasets/${encodeURIComponent(dataset.id)}`} title={dataset.description ?? undefined}>
                          {dataset.id}
                        </Link>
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
              {isDirectory ? (
                'Register a file of the directory, or several whose names a pattern takes.'
              ) : linked ? (
                <>
                  Register a table or view of the database <span className="mono">{source.database}</span>.
                </>
              ) : (
                'Register a table or view that is already in this database.'
              )}{' '}
              Transformations then read it from the schema <span className="mono">{source.schema}</span>, under
              the ID you give it.{' '}
              {isDirectory ? 'Registering copies no rows: loading the dataset does.' : 'No rows are copied.'}
            </EmptyState>
          )}

          {isDirectory && (
            <Section title="Files in the directory">
              {files.isPending ? (
                <Loading label="Looking for files…" />
              ) : files.isError ? (
                <ErrorNote error={files.error} onRetry={() => files.refetch()} />
              ) : files.data.length === 0 ? (
                <p className="muted">The directory holds no file.</p>
              ) : (
                <div className="panel">
                  <table className="grid plain" aria-label="Files in the directory">
                    <thead>
                      <tr>
                        <th scope="col">
                          <span className="th-label">File</span>
                        </th>
                        <th scope="col" className="num">
                          <span className="th-label">Size</span>
                        </th>
                        <th scope="col">
                          <span className="th-label">Last written</span>
                        </th>
                        <th scope="col">
                          <span className="th-label">Dataset</span>
                        </th>
                      </tr>
                    </thead>
                    <tbody>
                      {files.data.map((file) => (
                        <tr key={file.name}>
                          <td className="mono">{file.name}</td>
                          <td className="num">{sizeText(file.size)}</td>
                          <td>
                            <time dateTime={file.modifiedAt} title={file.modifiedAt}>
                              {formatMoment(file.modifiedAt)}
                            </time>
                          </td>
                          <td>
                            {file.datasetId === null ? (
                              <button
                                type="button"
                                className="button small for-change"
                                aria-label={`Register ${file.name}`}
                                onClick={() => {
                                  // The files that differ from this one only in their digits are offered with it.
                                  const others = (files.data ?? [])
                                    .filter((each) => each.datasetId === null)
                                    .map((each) => each.name)
                                  const group = fileGroups(others).find((each) => each.files.includes(file.name))
                                  setRegisteringFiles({ file: file.name, pattern: group?.pattern ?? file.name })
                                }}
                              >
                                <PlusIcon />
                                Register
                              </button>
                            ) : (
                              <Link className="mono" to={`${path}/datasets/${encodeURIComponent(file.datasetId)}`}>
                                {file.datasetId}
                              </Link>
                            )}
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </Section>
          )}
        </div>
      )}

      {(registeringFiles || pickedFiles) && (
        <RegisterFilesDialog
          key={pickedFiles ? pickedFiles.pattern : typeof registeringFiles === 'object' && registeringFiles ? registeringFiles.pattern : ''}
          source={source}
          picked={pickedFiles ?? (typeof registeringFiles === 'object' && registeringFiles ? registeringFiles : undefined)}
          onClose={closeRegisteringFiles}
          onReview={setFileRequest}
        />
      )}

      {fileRequest && (
        <ConfirmChangeDialog
          title={`Register dataset ${fileRequest.id}`}
          confirmLabel="Register dataset"
          preview={() => previewRegisterFileDataset(source.id, fileRequest)}
          apply={() => registerFileDataset(source.id, fileRequest)}
          onClose={() => setFileRequest(null)}
          onDone={() => {
            setFileRequest(null)
            closeRegisteringFiles()
            // A dataset of this ID that was read before it was removed is not this one.
            void queryClient.resetQueries({ queryKey: dataSourceKeys.dataset(source.id, fileRequest.id) })
            void queryClient.invalidateQueries({ queryKey: dataSourceKeys.source(source.id) })
            void queryClient.invalidateQueries({ queryKey: dataSourceKeys.all, exact: true })
            navigate(`${path}/datasets/${encodeURIComponent(fileRequest.id)}`)
          }}
        >
          <p>
            The dataset is recorded. A table is created for the rows of the files{' '}
            <span className="mono">{fileRequest.pattern}</span>, and a view named{' '}
            <span className="mono">
              {source.schema}.{fileRequest.id}
            </span>{' '}
            over it. No rows are copied yet: the dataset is loaded from its own page. The files are left as they are.
          </p>
        </ConfirmChangeDialog>
      )}

      {(registering || picked) && (
        <RegisterDatasetDialog
          key={picked ? relationText(picked) : ''}
          source={source}
          relation={picked}
          onClose={closeRegistering}
          onReview={setRequest}
        />
      )}

      {registeringMany && (
        <RegisterManyDialog
          source={{
            ...source,
            datasetCount: source.datasets.length,
            datasets: source.datasets.map((dataset) => ({
              id: dataset.id,
              backingRelation: dataset.backingRelation,
              description: dataset.description,
            })),
          }}
          onClose={() => setRegisteringMany(false)}
        />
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
            closeRegistering()
            // A dataset of this ID that was read before it was removed is not this one.
            void queryClient.resetQueries({ queryKey: dataSourceKeys.dataset(source.id, request.id) })
            void queryClient.invalidateQueries({ queryKey: dataSourceKeys.source(source.id) })
            void queryClient.invalidateQueries({ queryKey: dataSourceKeys.all, exact: true })
          }}
        >
          {linked ? (
            <p>
              The dataset is recorded. A linked table is created that reads{' '}
              <span className="mono">{relationText(request.backingRelation)}</span> in the database{' '}
              <span className="mono">{source.database}</span> whenever it is read, and a view named{' '}
              <span className="mono">
                {source.schema}.{request.id}
              </span>{' '}
              is created over it. No rows are copied, and nothing is changed on the other server.
            </p>
          ) : (
            <p>
              The dataset is recorded, and a view named{' '}
              <span className="mono">
                {source.schema}.{request.id}
              </span>{' '}
              is created over <span className="mono">{relationText(request.backingRelation)}</span>. No rows
              are copied, and <span className="mono">{relationText(request.backingRelation)}</span> is left as
              it is.
            </p>
          )}
        </ConfirmChangeDialog>
      )}

      {dropping && (
        <ConfirmChangeDialog
          title={`Delete source ${source.id}`}
          confirmLabel="Delete source"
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
            This removes the record of the source, with its description and the history of it, and its schema,{' '}
            <span className="mono">{source.schema}</span>
            {linked && ', and its link to the other database'}. It has no datasets, so nothing reads from it.
            {isDirectory && ' The directory, and every file in it, is left as it is.'}
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}
