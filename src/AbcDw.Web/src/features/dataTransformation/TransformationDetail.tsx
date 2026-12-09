import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { ApiError } from '../../api/client'
import { kindAndSize } from '../../api/dataKinds'
import { relationText } from '../../api/dataSources'
import {
  getTransformation,
  getTransformationRows,
  isUnderWay,
  listExecutions,
  previewRemoveTransformation,
  removeTransformation,
  transformationKeys,
  type Transformation,
  type TransformationRead,
} from '../../api/transformations'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { Pager } from '../../components/Pager'
import { TrashIcon } from '../../components/icons'
import { PagedRows } from '../dataSources/PagedRows'
import { RefreshControls } from './RefreshControls'
import { StatusBadge } from './StatusBadge'
import { took, when } from './runText'

const tabs = [
  { id: 'definition', label: 'Definition' },
  { id: 'rows', label: 'Rows' },
  { id: 'history', label: 'Refreshes' },
] as const

/** The transformation the address names. Opening another one starts this view afresh. */
export function TransformationDetail() {
  const { id = '' } = useParams()
  return <Detail key={id} id={id} />
}

function Detail({ id }: { id: string }) {
  const transformation = useQuery({
    queryKey: transformationKeys.one(id),
    queryFn: () => getTransformation(id),
    // While it is being refreshed, the view keeps up with it.
    refetchInterval: (query) =>
      query.state.data?.latestExecution && isUnderWay(query.state.data.latestExecution.status) ? 2000 : false,
  })

  if (transformation.isPending) {
    return <Loading label="Loading the transformation…" />
  }

  if (transformation.isError) {
    return transformation.error instanceof ApiError && transformation.error.status === 404 ? (
      <EmptyState title="There is no such transformation">
        No transformation is called <strong className="mono">{id}</strong>. It may have been removed.
      </EmptyState>
    ) : (
      <div className="pad">
        <ErrorNote error={transformation.error} onRetry={() => transformation.refetch()} />
      </div>
    )
  }

  return <Loaded transformation={transformation.data} />
}

const pathOf = (id: string) => `/data-transformation/transformations/${encodeURIComponent(id)}`

/** Something an input reads, with the way to where it can be looked at. */
function ReadLink({ read }: { read: TransformationRead }) {
  const to =
    read.kind === 'SourceDataset'
      ? `/data-sources/sources/${encodeURIComponent(read.sourceId ?? '')}/datasets/${encodeURIComponent(read.id)}`
      : read.kind === 'Reference'
        ? `/reference-data/${encodeURIComponent(read.id)}`
        : pathOf(read.id)
  return (
    <li>
      {read.kind === 'SourceDataset' ? 'Dataset' : read.kind}{' '}
      <Link className="mono" to={to}>
        {relationText(read.relation)}
      </Link>
    </li>
  )
}

function Loaded({ transformation }: { transformation: Transformation }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [removing, setRemoving] = useState(false)
  const [searchParams] = useSearchParams()
  const tab = tabs.find((candidate) => candidate.id === searchParams.get('tab'))?.id ?? 'definition'

  const { id, publication, latestExecution } = transformation
  const agrees = transformation.problems.length === 0
  const behind = publication !== null && publication.revision !== transformation.revision

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <div className="detail-title">
            <h2 className="mono">{id}</h2>
            {agrees ? (
              <span className="badge ok">As registered</span>
            ) : (
              <span className="badge warn">No longer as registered</span>
            )}
            {latestExecution && <StatusBadge status={latestExecution.status} />}
          </div>
          <p className="muted">
            {transformation.name && <>{transformation.name} · </>}
            published in <span className="mono">{relationText(transformation.table)}</span> · revision{' '}
            {transformation.revision} ·{' '}
            {publication === null
              ? 'never published, so its table is empty'
              : `${publication.rowCount.toLocaleString()} ${publication.rowCount === 1 ? 'row' : 'rows'} published ${when(publication.publishedAt)}`}
          </p>
          {transformation.description && <p className="muted">{transformation.description}</p>}
        </div>
        <div className="detail-actions">
          <Link className="button" to={`${pathOf(id)}/change`}>
            Change
          </Link>
          <button type="button" className="button danger" onClick={() => setRemoving(true)}>
            <TrashIcon />
            Remove
          </button>
        </div>
      </header>

      <div className="toolbar">
        <p className="muted">
          {latestExecution === null ? (
            'It has not been refreshed yet.'
          ) : (
            <>
              Last refresh{' '}
              <Link to={`/data-transformation/runs/${latestExecution.runId}`}>{when(latestExecution.runStartedAt)}</Link>
              {latestExecution.reason && <>: {latestExecution.reason}</>}
            </>
          )}
        </p>
        <RefreshControls
          transformationId={id}
          hasUpstream={transformation.reads.some((read) => read.kind === 'Transformation')}
        />
      </div>

      <nav className="tabs" aria-label="Views of the transformation">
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

      {tab === 'definition' && (
        <div className="detail-body">
          {!agrees && (
            <div className="note warning" role="alert">
              <p>
                <strong>The database no longer agrees with what was registered</strong>, so it will not be refreshed.
              </p>
              <ul>
                {transformation.problems.map((problem) => (
                  <li key={problem}>{problem}</li>
                ))}
              </ul>
            </div>
          )}
          {behind && (
            <div className="note warning" role="status">
              <p>
                The table holds what revision {publication.revision} produced. The next refresh empties it and loads
                what revision {transformation.revision} returns.
              </p>
            </div>
          )}

          <h3>SQL</h3>
          <pre className="sql-text">{transformation.sql}</pre>

          <h3>Columns</h3>
          <div className="panel">
            <table className="grid plain">
              <thead>
                <tr>
                  <th scope="col"><span className="th-label">Column</span></th>
                  <th scope="col"><span className="th-label">Kind of value</span></th>
                  <th scope="col"><span className="th-label">Must have a value</span></th>
                  <th scope="col"><span className="th-label">Part of the ID</span></th>
                </tr>
              </thead>
              <tbody>
                {transformation.columns.map((column) => (
                  <tr key={column.name}>
                    <td className="mono">{column.name}</td>
                    <td>{kindAndSize(column.dataKind, column.maxLength, column.precision, column.scale)}</td>
                    <td>{column.isNullable ? 'No' : 'Yes'}</td>
                    <td>{transformation.idColumns.includes(column.name) ? 'Yes' : ''}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          <div className="two-lists">
            <div>
              <h3>Reads</h3>
              {transformation.reads.length === 0 ? (
                <p className="muted">Nothing that is registered.</p>
              ) : (
                <ul>
                  {transformation.reads.map((read) => (
                    <ReadLink key={relationText(read.relation)} read={read} />
                  ))}
                </ul>
              )}
            </div>
            <div>
              <h3>Read by</h3>
              {transformation.readBy.length === 0 ? (
                <p className="muted">No other transformation.</p>
              ) : (
                <ul>
                  {transformation.readBy.map((reader) => (
                    <li key={reader}>
                      Transformation{' '}
                      <Link className="mono" to={pathOf(reader)}>
                        {reader}
                      </Link>
                    </li>
                  ))}
                </ul>
              )}
            </div>
          </div>
        </div>
      )}

      {tab === 'rows' && (
        <PagedRows
          keyOf={(request) => transformationKeys.rows(id, request)}
          read={(request) => getTransformationRows(id, request)}
          empty={
            <EmptyState title="Its table holds no rows">
              {publication === null
                ? 'It has not been refreshed yet.'
                : 'Its input returned none when it was last refreshed.'}
            </EmptyState>
          }
        />
      )}

      {tab === 'history' && <History id={id} />}

      {removing && (
        <ConfirmChangeDialog
          title={`Remove transformation ${id}`}
          confirmLabel="Remove transformation"
          danger
          typeToConfirm={publication !== null && publication.rowCount > 0 ? id : undefined}
          preview={() => previewRemoveTransformation(id)}
          apply={() => removeTransformation(id)}
          onClose={() => setRemoving(false)}
          onDone={() => {
            navigate('/data-transformation')
            queryClient.removeQueries({ queryKey: transformationKeys.one(id) })
            void queryClient.invalidateQueries({ queryKey: transformationKeys.all, exact: true })
          }}
        >
          <p>
            This drops the table <span className="mono">{relationText(transformation.table)}</span> with every row in
            it, the view and procedures of the transformation, and the record of it. What it reads is left as it is,
            and so are the runs that refreshed it.
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}

/** What refreshing the transformation did, the newest first. */
function History({ id }: { id: string }) {
  const [page, setPage] = useState(0)
  const [pageSize, setPageSize] = useState(25)
  const executions = useQuery({
    queryKey: transformationKeys.executions(id, pageSize, page * pageSize),
    queryFn: () => listExecutions(id, pageSize, page * pageSize),
  })

  if (executions.isPending) {
    return <Loading label="Loading its refreshes…" />
  }

  if (executions.isError) {
    return (
      <div className="pad">
        <ErrorNote error={executions.error} onRetry={() => executions.refetch()} />
      </div>
    )
  }

  if (executions.data.totalCount === 0) {
    return <EmptyState title="It has not been refreshed yet">Its table is empty until it is.</EmptyState>
  }

  return (
    <div className="detail-body">
      <div className="panel">
        <table className="grid plain">
          <thead>
            <tr>
              <th scope="col"><span className="th-label">Run</span></th>
              <th scope="col"><span className="th-label">Status</span></th>
              <th scope="col"><span className="th-label">Revision</span></th>
              <th scope="col"><span className="th-label">Rows read</span></th>
              <th scope="col"><span className="th-label">Added</span></th>
              <th scope="col"><span className="th-label">Changed</span></th>
              <th scope="col"><span className="th-label">Took</span></th>
              <th scope="col"><span className="th-label">Why</span></th>
            </tr>
          </thead>
          <tbody>
            {executions.data.items.map((execution) => (
              <tr key={execution.id}>
                <td>
                  <Link to={`/data-transformation/runs/${execution.runId}`}>{when(execution.runStartedAt)}</Link>
                </td>
                <td><StatusBadge status={execution.status} /></td>
                <td>{execution.revision}</td>
                <td>{execution.rowsRead?.toLocaleString() ?? '–'}</td>
                <td>{execution.rowsAdded?.toLocaleString() ?? '–'}</td>
                <td>{execution.rowsChanged?.toLocaleString() ?? '–'}</td>
                <td>{took(execution.startedAt, execution.completedAt)}</td>
                <td className="reason">{execution.reason ?? ''}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <Pager
        page={page}
        pageSize={pageSize}
        total={executions.data.totalCount}
        noun="refreshes"
        onPage={setPage}
        onPageSize={(size) => {
          setPageSize(size)
          setPage(0)
        }}
      />
    </div>
  )
}
