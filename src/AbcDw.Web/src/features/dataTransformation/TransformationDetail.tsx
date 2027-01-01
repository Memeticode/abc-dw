import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { ApiError } from '../../api/client'
import { kindAndSize } from '../../api/dataKinds'
import { relationText } from '../../api/dataSources'
import {
  getTransformation,
  getTransformationRows,
  isSettling,
  listExecutions,
  previewRemoveTransformation,
  removeTransformation,
  transformationKeys,
  type Transformation,
} from '../../api/transformations'
import { failing } from '../../api/validations'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { Pager } from '../../components/Pager'
import { Section } from '../../components/Section'
import { TrashIcon } from '../../components/icons'
import { PagedRows } from '../dataSources/PagedRows'
import { ExecutionsTable } from './ExecutionsTable'
import { tagOf } from './incrementalTags'
import { pathOf } from './paths'
import { ReadLink } from './ReadLink'
import { RefreshControls } from './RefreshControls'
import { StatusBadge } from './StatusBadge'
import { when } from './runText'
import { TransformationDependencies } from './TransformationDependencies'
import { TransformationConstraints } from './TransformationConstraints'
import { TransformationHistory } from './TransformationHistory'
import { TransformationIndexes } from './TransformationIndexes'
import { TransformationTags } from './TransformationTags'
import { TransformationValidations } from './TransformationValidations'
import { ValidationStatusBadge } from './ValidationBadges'
import { summaryText } from './validationText'

const tabs = [
  { id: 'definition', label: 'Definition' },
  { id: 'rows', label: 'Rows' },
  { id: 'validations', label: 'Validations' },
  { id: 'dependencies', label: 'Dependencies' },
  { id: 'refreshes', label: 'Refreshes' },
  { id: 'history', label: 'History' },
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
    // While it is being refreshed, and its validations are checked after that, the view keeps up with it.
    refetchInterval: (query) => (isSettling(query.state.data?.latestExecution ?? null) ? 2000 : false),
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

function Loaded({ transformation }: { transformation: Transformation }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [removing, setRemoving] = useState(false)
  const [searchParams] = useSearchParams()
  const tab = tabs.find((candidate) => candidate.id === searchParams.get('tab'))?.id ?? 'definition'

  const { id, publication, latestExecution, validations, cleared } = transformation
  const notPassing = failing(validations)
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
            {cleared !== null ? (
              <span className="badge">Cleared</span>
            ) : (
              latestExecution && <StatusBadge status={latestExecution.status} />
            )}
            <ValidationStatusBadge summary={validations} />
            {transformation.earlierValues.length > 0 && (
              <span className="badge warn" title="Its table holds rows loaded with an earlier value of an environment variable">
                Earlier values
              </span>
            )}
          </div>
          <p className="muted">
            published in <span className="mono">{relationText(transformation.table)}</span> · revision{' '}
            {transformation.revision} ·{' '}
            {cleared !== null
              ? 'cleared by a change, so its table is empty'
              : publication === null
                ? 'never published, so its table is empty'
              : `${publication.rowCount.toLocaleString()} ${publication.rowCount === 1 ? 'row' : 'rows'} published ${when(publication.publishedAt)}`}
          </p>
        </div>
        <div className="detail-actions">
          <Link className="button for-change" to={`${pathOf(id)}/change`}>
            Change
          </Link>
          <button type="button" className="button danger for-change" onClick={() => setRemoving(true)}>
            <TrashIcon />
            Remove
          </button>
        </div>
      </header>

      <div className="toolbar">
        <p className="muted">
          {cleared !== null ? (
            <>
              Its table was cleared {when(cleared.at)}
              {cleared.by && <> by {cleared.by}</>}, by a change to{' '}
              {cleared.byTransformationId === id ? (
                'it'
              ) : (
                <>
                  <Link className="mono" to={pathOf(cleared.byTransformationId)}>
                    {cleared.byTransformationId}
                  </Link>
                  , whose rows its rows referred to
                </>
              )}
              . It has not been refreshed since.
            </>
          ) : latestExecution === null ? (
            'It has not been refreshed yet.'
          ) : (
            <>
              Last refresh{' '}
              <Link to={`/data-transformation/runs/${latestExecution.runId}`}>{when(latestExecution.runStartedAt)}</Link>
              {latestExecution.reason && <>: {latestExecution.reason}</>}
            </>
          )}
        </p>
        <RefreshControls transformationId={id} />
      </div>

      {transformation.earlierValues.length > 0 && (
        <div className="note warning tab-note" role="status">
          <p>
            <strong>Its table holds rows that were loaded with an earlier value of an environment variable.</strong>{' '}
            {transformation.earlierValues.map((earlier, index) => (
              <span key={earlier.variable}>
                {index > 0 && ' '}
                <span className="mono">{earlier.variable}</span> was{' '}
                {earlier.value === '' ? 'empty text' : <span className="mono">{earlier.value}</span>} when the table was
                loaded, and was given another value {when(earlier.changedAt)}.
              </span>
            ))}{' '}
            Its SQL reads with the value there is now, so what a refresh loads from here on is loaded with that. A
            reload brings every row to it{transformation.incremental.length > 0 && ', which an incremental refresh does not'}.
          </p>
        </div>
      )}

      <nav className="tabs" aria-label="Views of the transformation">
        {tabs.map((candidate) => (
          <Link
            key={candidate.id}
            to={{ search: candidate.id === 'definition' ? '' : `?tab=${candidate.id}` }}
            className={candidate.id === tab ? 'active' : undefined}
            aria-current={candidate.id === tab ? 'page' : undefined}
          >
            {candidate.label}
            {candidate.id === 'validations' && notPassing > 0 && (
              <>
                {' '}
                <span className={`badge ${validations.errors > 0 ? 'danger' : 'warn'}`} title={summaryText(validations)}>
                  {notPassing.toLocaleString()}
                  <span className="visually-hidden"> not passing</span>
                </span>
              </>
            )}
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

          {/* What people call it, what it is for, and what it is marked with, none of which makes a new revision. */}
          <div className="panel facts">
            <dl className="values description-values">
              <div>
                <dt>Name</dt>
                <dd>{transformation.name ?? <span className="muted">None</span>}</dd>
              </div>
              <div>
                <dt>Description</dt>
                <dd>{transformation.description ?? <span className="muted">None</span>}</dd>
              </div>
              <div>
                <dt>Tags</dt>
                <dd>
                  <TransformationTags transformation={transformation} />
                </dd>
              </div>
            </dl>
          </div>

          {/* Each part of the definition folds away under its heading, as those of a dataset and of a reference do. */}
          <Section title="SQL">
            <pre className="sql-text">{transformation.sql}</pre>
          </Section>
          {transformation.incremental.length > 0 && (
            <Section title="Incremental SQL">
              <p className="field-hint">
                What stands where the tag is when the transformation is refreshed incrementally. Such a refresh adds
                and changes the rows the SQL then returns, and deletes none.
              </p>
              {transformation.incremental.map((piece) => (
                <div className="incremental-piece-shown" key={piece.name ?? ''}>
                  <span className="mono">{tagOf(piece.name)}</span>
                  <pre className="sql-text">{piece.sql}</pre>
                </div>
              ))}
              <details className="incremental-query">
                <summary>The incremental query</summary>
                <pre className="sql-text">{transformation.incrementalSql}</pre>
              </details>
            </Section>
          )}

          <Section title="Columns">
            <div className="panel">
              <table className="grid plain">
                <thead>
                  <tr>
                    <th scope="col"><span className="th-label">Column</span></th>
                    <th scope="col"><span className="th-label">Kind of value</span></th>
                    <th scope="col"><span className="th-label">Must have a value</span></th>
                    <th scope="col"><span className="th-label">Merge key</span></th>
                  </tr>
                </thead>
                <tbody>
                  {transformation.identityColumn !== null && (
                    <tr>
                      <td>
                        <span className="mono">{transformation.identityColumn}</span>
                        <span className="badge identity-key" title="The primary key of the table. The SQL does not return it.">
                          Identity key
                        </span>
                      </td>
                      <td>Int64, numbered by the database</td>
                      <td>Yes</td>
                      <td></td>
                    </tr>
                  )}
                  {transformation.columns.map((column) => (
                    <tr key={column.name}>
                      <td className="mono">{column.name}</td>
                      <td>{kindAndSize(column.dataKind, column.maxLength, column.precision, column.scale)}</td>
                      <td>{column.isNullable ? 'No' : 'Yes'}</td>
                      <td>{transformation.mergeKeyColumns.includes(column.name) ? 'Yes' : ''}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </Section>

          <TransformationIndexes transformation={transformation} />

          <TransformationConstraints transformation={transformation} />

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
        </div>
      )}

      {tab === 'rows' && (
        <PagedRows
          columns={transformation.columns}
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

      {tab === 'validations' && <TransformationValidations transformation={transformation} />}

      {tab === 'dependencies' && <TransformationDependencies transformation={transformation} />}

      {tab === 'refreshes' && <Refreshes id={id} />}

      {tab === 'history' && <TransformationHistory transformation={transformation} />}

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
            it, the view and procedures of the transformation, and the record of it
            {validations.total > 0 && ', with its validations and what checking them found'}. What it reads is left as it
            is, and so are the runs that refreshed it.
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}

/** What refreshing the transformation did, the newest first. */
function Refreshes({ id }: { id: string }) {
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
      <ExecutionsTable executions={executions.data.items} by="run" />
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
