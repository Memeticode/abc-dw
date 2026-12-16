import { useQuery } from '@tanstack/react-query'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { ApiError } from '../../api/client'
import { kindAndSize } from '../../api/dataKinds'
import {
  dataSourceKeys,
  getDataSource,
  getRelationColumns,
  getRelationRows,
  listDataSources,
  relationText,
  type DataSource,
  type RelationName,
} from '../../api/dataSources'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { ChevronLeftIcon, PlusIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { ConstraintsAndIndexes } from './ConstraintsAndIndexes'
import { PagedRows } from './PagedRows'
import { datasetText, datasetsByRelation } from './registered'

// The definition comes first and is what the view opens on: it says what the rows are made of.
const tabs = [
  { id: 'definition', label: 'Definition' },
  { id: 'rows', label: 'Rows' },
] as const

/**
 * A table or view that a source could read and that is not registered: what is in it, as it
 * is now, and a way to register it. Opening another one starts this view afresh.
 */
export function RelationPreview() {
  const { sourceId = '', schema = '', name = '' } = useParams()
  return <Preview key={`${sourceId}/${schema}/${name}`} sourceId={sourceId} relation={{ schema, name }} />
}

function Preview({ sourceId, relation }: { sourceId: string; relation: RelationName }) {
  const source = useQuery({ queryKey: dataSourceKeys.definition(sourceId), queryFn: () => getDataSource(sourceId) })

  if (source.isPending) {
    return <Loading label="Loading the source…" />
  }

  if (source.isError) {
    return source.error instanceof ApiError && source.error.status === 404 ? (
      <EmptyState title="There is no such source">
        Nothing is called <strong className="mono">{sourceId}</strong>. It may have been deleted.
      </EmptyState>
    ) : (
      <div className="pad">
        <ErrorNote error={source.error} onRetry={() => source.refetch()} />
      </div>
    )
  }

  return <Loaded source={source.data} relation={relation} />
}

function Loaded({ source, relation }: { source: DataSource; relation: RelationName }) {
  const navigate = useNavigate()
  const [searchParams] = useSearchParams()
  const tab = tabs.find((candidate) => candidate.id === searchParams.get('tab'))?.id ?? 'definition'
  const sourcePath = `/data-sources/sources/${encodeURIComponent(source.id)}`
  const text = relationText(relation)

  // A table or view is registered once. One that was registered more than once before that
  // was refused is still read by each of its datasets.
  const sources = useQuery({ queryKey: dataSourceKeys.all, queryFn: listDataSources })
  const reading = datasetsByRelation(source, sources.data ?? []).get(text) ?? []

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <Link className="back-link" to={sourcePath}>
            <ChevronLeftIcon />
            {source.id}
          </Link>
          <div className="detail-title">
            <h2 className="mono">{text}</h2>
            {reading.length === 0 ? <span className="badge">Not registered</span> : <span className="badge ok">Registered</span>}
          </div>
          <p className="muted">
            {source.connectionId === null ? (
              'a table or view of this database'
            ) : (
              <>
                a table or view of the database <span className="mono">{source.database}</span>, through connection{' '}
                <Link className="mono" to={`/data-sources/connections/${encodeURIComponent(source.connectionId)}`}>
                  {source.connectionId}
                </Link>
              </>
            )}{' '}
            · shown as it is now, and nothing is kept
            {reading.length > 0 && (
              <>
                {' '}
                · read by{' '}
                {reading.map((dataset, index) => (
                  <span key={`${dataset.sourceId}.${dataset.id}`}>
                    {index > 0 && ', '}
                    <Link
                      className="mono"
                      to={`/data-sources/sources/${encodeURIComponent(dataset.sourceId)}/datasets/${encodeURIComponent(dataset.id)}`}
                    >
                      {datasetText(dataset, source)}
                    </Link>
                  </span>
                ))}
              </>
            )}
          </p>
        </div>
        {!sources.isPending && reading.length === 0 && (
          <button
            type="button"
            className="button primary for-change"
            onClick={() => navigate(sourcePath, { state: { register: relation } })}
          >
            <PlusIcon />
            Register as dataset
          </button>
        )}
      </header>

      <nav className="tabs" aria-label="Views of the table or view">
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
          keyOf={(request) => dataSourceKeys.relationRows(source.id, relation, request)}
          read={(request) => getRelationRows(source.id, relation, request)}
          empty={
            <EmptyState title="It has no rows">
              <span className="mono">{text}</span> holds none at the moment.
            </EmptyState>
          }
        />
      )}
      {tab === 'definition' && <Definition source={source} relation={relation} />}
    </div>
  )
}

/**
 * What the table or view is made of now: its columns, each with the kind of value it would
 * have in a dataset, and its constraints and indexes.
 */
function Definition({ source, relation }: { source: DataSource; relation: RelationName }) {
  const columns = useQuery({
    queryKey: dataSourceKeys.relationColumns(source.id, relation),
    queryFn: () => getRelationColumns(source.id, relation),
    staleTime: 0,
  })

  return (
    <div className="detail-body">
      <Section title="Columns">
        {columns.isPending ? (
          <Loading label="Reading its columns…" />
        ) : columns.isError ? (
          <ErrorNote error={columns.error} onRetry={() => columns.refetch()} />
        ) : (
          <>
            <div className="panel">
              <table className="grid plain">
                <thead>
                  <tr>
                    <th scope="col">
                      <span className="th-label">Column</span>
                    </th>
                    <th scope="col">
                      <span className="th-label">Type there</span>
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
                  {columns.data.map((column) => (
                    <tr key={column.name}>
                      <td>
                        <span className="mono">{column.name}</span>
                        {column.comment && <p className="column-comment">{column.comment}</p>}
                      </td>
                      <td className="mono muted">{column.typeName}</td>
                      {column.dataKind === null ? (
                        <td colSpan={2} className="muted">
                          Cannot be part of a dataset. {column.unusable}
                        </td>
                      ) : (
                        <>
                          <td>{kindAndSize(column.dataKind, column.maxLength, column.precision, column.scale)}</td>
                          <td>{column.isNullable ? 'Yes' : 'No'}</td>
                        </>
                      )}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <p className="muted detail-note">
              A column that cannot be part of a dataset is not among the rows shown here either. Registering
              fixes the columns a dataset has and the kind of value of each, whatever happens to this table or
              view later.
            </p>
            {columns.data.some((column) => column.comment !== null) && (
              <p className="muted detail-note">
                The comment under a column is the one the database keeps with it, read as it is now. It can only be
                changed there. Once the table or view is registered, its columns can be given comments of your own
                as well.
              </p>
            )}
          </>
        )}
      </Section>

      <ConstraintsAndIndexes source={source} relation={relation}>
        <p className="muted detail-note">
          The constraints and indexes are read where <span className="mono">{relationText(relation)}</span> is,
          as they are now. Registering records nothing of them: the page of a dataset shows those of the table
          it reads, as they are then.
        </p>
      </ConstraintsAndIndexes>
    </div>
  )
}
