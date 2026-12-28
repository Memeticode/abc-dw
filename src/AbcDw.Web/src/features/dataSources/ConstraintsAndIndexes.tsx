import { useQuery } from '@tanstack/react-query'
import type { ReactNode } from 'react'
import { Link } from 'react-router'
import { errorText } from '../../api/client'
import { connectionKeys, getConnection, getConnectionKinds, kindLabels, type ConnectionKindState } from '../../api/connections'
import {
  dataSourceKeys,
  getRelationConstraints,
  getRelationIndexes,
  listRelations,
  relationText,
  type DataSource,
  type RelationConstraint,
  type RelationConstraintKind,
  type RelationIndex,
  type RelationName,
} from '../../api/dataSources'
import { ErrorNote } from '../../components/Feedback'
import { Section } from '../../components/Section'

const constraintKinds: Record<RelationConstraintKind, string> = {
  PrimaryKey: 'Primary key',
  Unique: 'Unique',
  ForeignKey: 'Foreign key',
  Check: 'Check',
  Exclusion: 'Exclusion',
}

/** A name that the address of a table or view can carry, and that the API takes. */
const writable = /^[A-Za-z_][A-Za-z0-9_]*$/

/**
 * The constraints and the indexes of a table or view that a source reads, as the database
 * that holds it has them now. They are asked for each time this is shown, and nothing is
 * kept of them: a dataset's view has none of its own, so those behind a dataset are the
 * ones of the table that supplies its rows.
 *
 * For a table on another server, reading them needs more of this database than a connection
 * does. While that is missing this says so, and where it is installed, and asks for nothing.
 *
 * Each of the two is a part of its own that can be folded away. What is given as its children
 * is said under the two, about what they are, and is left out while there is nothing of them
 * to show.
 */
export function ConstraintsAndIndexes({
  source,
  relation,
  children,
}: {
  source: DataSource
  relation: RelationName
  children?: ReactNode
}) {
  const linked = source.connectionId !== null
  const connection = useQuery({
    queryKey: connectionKeys.definition(source.connectionId ?? ''),
    queryFn: () => getConnection(source.connectionId ?? ''),
    enabled: linked,
  })
  const kinds = useQuery({ queryKey: connectionKeys.kinds, queryFn: getConnectionKinds, enabled: linked })
  const kind = kinds.data?.find((each) => each.kind === connection.data?.kind)

  // When what the database can do could not be found out, the question is put all the same,
  // and the answer says what is wrong.
  const known = !linked || (!connection.isPending && !kinds.isPending)
  const lacking = kind !== undefined && kind.definitions !== 'Available' ? kind : null
  const ask = known && lacking === null

  const constraints = useQuery({
    queryKey: dataSourceKeys.relationConstraints(source.id, relation),
    queryFn: () => getRelationConstraints(source.id, relation),
    enabled: ask,
    staleTime: 0,
  })
  const indexes = useQuery({
    queryKey: dataSourceKeys.relationIndexes(source.id, relation),
    queryFn: () => getRelationIndexes(source.id, relation),
    enabled: ask,
    staleTime: 0,
  })

  // What kind of thing it is decides how having none is put. The tree asks for the same list.
  const relations = useQuery({
    queryKey: dataSourceKeys.relations(source.id),
    queryFn: () => listRelations(source.id),
    enabled: ask,
  })
  const relationKind = relations.data?.find(
    (each) => each.schema === relation.schema && each.name === relation.name,
  )?.kind
  const text = relationText(relation)

  if (lacking !== null) {
    return <Lacking kind={lacking} />
  }

  if (!known) {
    return (
      <Section title="Constraints and indexes">
        <Reading />
      </Section>
    )
  }

  // A server that does not answer is said once, not once for each of the two.
  if (constraints.isError && indexes.isError && errorText(constraints.error) === errorText(indexes.error)) {
    return (
      <Section title="Constraints and indexes">
        <ErrorNote
          error={constraints.error}
          onRetry={() => {
            void constraints.refetch()
            void indexes.refetch()
          }}
        />
      </Section>
    )
  }

  return (
    <>
      <Section title="Constraints">
        {constraints.isPending ? (
          <Reading />
        ) : constraints.isError ? (
          <ErrorNote error={constraints.error} onRetry={() => constraints.refetch()} />
        ) : constraints.data.length === 0 ? (
          <p className="muted">
            {relationKind === 'View'
              ? 'A view has no constraints of its own. What holds for its rows is decided by the tables it reads.'
              : relationKind === 'Synonym'
                ? 'A synonym has no constraints of its own, whatever it names.'
                : `${text} has no constraints.`}
          </p>
        ) : (
          <Constraints source={source} constraints={constraints.data} />
        )}
      </Section>

      <Section title="Indexes">
        {indexes.isPending ? (
          <Reading />
        ) : indexes.isError ? (
          <ErrorNote error={indexes.error} onRetry={() => indexes.refetch()} />
        ) : indexes.data.length === 0 ? (
          <p className="muted">
            {relationKind === 'View'
              ? 'This view has no indexes of its own. Reading it uses the indexes of the tables it reads.'
              : relationKind === 'Synonym'
                ? 'A synonym has no indexes of its own, whatever it names.'
                : `${text} has no indexes.`}
          </p>
        ) : (
          <Indexes indexes={indexes.data} />
        )}
      </Section>

      {children}
    </>
  )
}

function Reading() {
  return (
    <p className="muted" role="status">
      Reading them where the table is…
    </p>
  )
}

/** Says that the database lacks what reading them on another server needs, and where that is put right. */
function Lacking({ kind }: { kind: ConnectionKindState }) {
  return (
    <Section title="Constraints and indexes">
      <div className="note" role="status">
        <p>
          The constraints and indexes of a table on a {kindLabels[kind.kind]} cannot be read yet. {kind.definitionsReason}
        </p>
        {kind.definitions === 'CanBeEnabled' && (
          <p>
            <Link to="/data-sources/connections">It can be installed under Connections, at the top of the list.</Link>{' '}
            Nothing else about the source depends on it.
          </p>
        )}
      </div>
    </Section>
  )
}

function Constraints({ source, constraints }: { source: DataSource; constraints: RelationConstraint[] }) {
  return (
    <div className="panel">
      <table className="grid plain definition">
        <thead>
          <tr>
            <th scope="col">
              <span className="th-label">Constraint</span>
            </th>
            <th scope="col">
              <span className="th-label">Kind</span>
            </th>
            <th scope="col">
              <span className="th-label">Columns</span>
            </th>
            <th scope="col">
              <span className="th-label">Definition</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {constraints.map((constraint) => (
            <tr key={constraint.name}>
              <td className="mono">{constraint.name}</td>
              <td>
                {constraintKinds[constraint.kind]}
                {!constraint.isValidated && (
                  <>
                    {' '}
                    <span
                      className="badge warn"
                      title="The database does not vouch that every row keeps this rule: it was added without the rows that were there being checked, or it is switched off."
                    >
                      Not validated
                    </span>
                  </>
                )}
              </td>
              <td className="wrap">
                <span className="mono">{constraint.columns.join(', ')}</span>
                {constraint.referencedRelation && (
                  <div className="muted">
                    refers to <Referenced source={source} relation={constraint.referencedRelation} />{' '}
                    <span className="mono">({constraint.referencedColumns.join(', ')})</span>
                  </div>
                )}
              </td>
              <td className="mono wrap">{constraint.definition}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

/**
 * The table a foreign key refers to, as a way to it: the dataset that reads it when there is
 * exactly one, and otherwise the table itself, as one that could be registered.
 */
function Referenced({ source, relation }: { source: DataSource; relation: RelationName }) {
  const text = relationText(relation)
  const reading = source.datasets.filter((dataset) => relationText(dataset.backingRelation) === text)
  const sourcePath = `/data-sources/sources/${encodeURIComponent(source.id)}`

  if (reading.length === 1) {
    return (
      <Link className="mono" to={`${sourcePath}/datasets/${encodeURIComponent(reading[0].id)}`}>
        {text}
      </Link>
    )
  }

  // A name the address cannot carry is shown and leads nowhere.
  return writable.test(relation.schema) && writable.test(relation.name) ? (
    <Link
      className="mono"
      to={`${sourcePath}/relations/${encodeURIComponent(relation.schema)}/${encodeURIComponent(relation.name)}`}
    >
      {text}
    </Link>
  ) : (
    <span className="mono">{text}</span>
  )
}

function Indexes({ indexes }: { indexes: RelationIndex[] }) {
  return (
    <div className="panel">
      <table className="grid plain definition">
        <thead>
          <tr>
            <th scope="col">
              <span className="th-label">Index</span>
            </th>
            <th scope="col">
              <span className="th-label">Ordered by</span>
            </th>
            <th scope="col">
              <span className="th-label">Unique</span>
            </th>
            <th scope="col">
              <span className="th-label">Method</span>
            </th>
            <th scope="col">
              <span className="th-label">Details</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {indexes.map((index) => (
            <tr key={index.name}>
              <td className="mono">{index.name}</td>
              <td className="mono wrap">
                {index.keyColumns.length === 0
                  ? '—'
                  : index.keyColumns
                      .map((column) => `${column.expression}${column.isDescending ? ' DESC' : ''}`)
                      .join(', ')}
              </td>
              <td>{index.isUnique ? 'Yes' : 'No'}</td>
              <td>{index.method}</td>
              <td className="wrap">
                {index.includedColumns.length > 0 && (
                  <div>
                    <span className="muted">also holds</span>{' '}
                    <span className="mono">{index.includedColumns.join(', ')}</span>
                  </div>
                )}
                {index.filter !== null && (
                  <div>
                    <span className="muted">only rows where</span> <span className="mono">{index.filter}</span>
                  </div>
                )}
                {index.constraint !== null && (
                  <div>
                    <span className="muted">enforces</span> <span className="mono">{index.constraint}</span>
                  </div>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
