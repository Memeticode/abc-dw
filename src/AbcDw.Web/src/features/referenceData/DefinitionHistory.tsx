import { useQuery } from '@tanstack/react-query'
import { kindAndSize } from '../../api/dataKinds'
import {
  getDefinitionChanges,
  queryKeys,
  type DefinitionChange,
  type DefinitionChangeKind,
  type DefinitionColumn,
  type Reference,
} from '../../api/references'
import { ErrorNote, Loading } from '../../components/Feedback'
import { KeyIcon } from '../../components/icons'
import { listed } from '../dataTransformation/changeText'
import { formatMoment } from './values'

const kindLabels: Record<DefinitionChangeKind, string> = {
  Existing: 'Already there',
  Created: 'Created',
  ColumnsChanged: 'Columns changed',
  IndexAdded: 'Index added',
  IndexDropped: 'Index dropped',
  ForeignKeyAdded: 'Foreign key added',
  ForeignKeyDropped: 'Foreign key dropped',
  CheckAdded: 'Check added',
  CheckDropped: 'Check dropped',
  DescriptionChanged: 'Description changed',
}

const kindClasses: Record<DefinitionChangeKind, string> = {
  Existing: '',
  Created: 'event-created',
  ColumnsChanged: 'event-updated',
  IndexAdded: 'event-created',
  IndexDropped: 'event-deleted',
  ForeignKeyAdded: 'event-created',
  ForeignKeyDropped: 'event-deleted',
  CheckAdded: 'event-created',
  CheckDropped: 'event-deleted',
  DescriptionChanged: 'event-updated',
}

/**
 * What was done to the definition of a reference, the latest first: its creation, and each
 * time columns were added, dropped, or changed, an index, a foreign key, or a check came or
 * went, or the reference was described otherwise, with who did it, when, and why.
 */
export function DefinitionHistory({ reference }: { reference: Reference }) {
  const changes = useQuery({
    queryKey: queryKeys.definitionChanges(reference.id),
    queryFn: () => getDefinitionChanges(reference.id),
  })

  if (changes.isPending) {
    return <Loading label="Loading what was done to the definition…" />
  }

  if (changes.isError) {
    return <ErrorNote error={changes.error} onRetry={() => changes.refetch()} />
  }

  return (
    <ol className="timeline">
      {changes.data.map((change, index) => (
        // The list is the latest first, so the entry before one comes after it.
        <li key={change.sequence}>
          <Entry change={change} before={changes.data[index + 1] ?? null} />
        </li>
      ))}
    </ol>
  )
}

/**
 * One time something was done to the definition: what, when, by whom, and why, and then what
 * it did. A change to the columns says what it changed, and a change to the description what
 * it said before and after, set against the entry before it. The first entry shows the
 * description and the columns as they were then, and for a reference that was created with
 * constraints or indexes, those.
 */
function Entry({ change, before }: { change: DefinitionChange; before: DefinitionChange | null }) {
  return (
    <>
      <div className="timeline-head">
        <span className={`badge ${kindClasses[change.kind]}`}>{kindLabels[change.kind]}</span>
        {change.detail && change.kind !== 'Created' && <span>{change.detail}</span>}
        {change.changedAt && (
          <time dateTime={change.changedAt} title={change.changedAt}>
            {formatMoment(change.changedAt)}
          </time>
        )}
        {change.kind !== 'Existing' && <span className="muted">by {change.changedBy ?? 'someone unknown'}</span>}
      </div>
      {change.comment && <p className="timeline-comment">{change.comment}</p>}

      {change.kind === 'Existing' && (
        <p className="muted">
          The reference was made before changes to its definition were kept, so what was done to it until then is not
          known. These are the columns it had when they began to be kept.
        </p>
      )}

      {change.kind === 'Created' || change.kind === 'Existing' || before === null ? (
        <>
          {change.description !== null && (
            <dl className="values description-values">
              <div>
                <dt>Description</dt>
                <dd>{change.description}</dd>
              </div>
            </dl>
          )}
          <Columns columns={change.columns} />
          {change.kind === 'Created' && change.detail && <CreatedWith detail={change.detail} />}
        </>
      ) : change.kind === 'DescriptionChanged' ? (
        <dl className="values description-values">
          <div>
            <dt>Before</dt>
            <dd className={before.description === null ? 'null' : 'was'}>{before.description ?? 'none'}</dd>
          </div>
          <div>
            <dt>After</dt>
            <dd className={change.description === null ? 'null' : undefined}>{change.description ?? 'none'}</dd>
          </div>
        </dl>
      ) : change.kind === 'ColumnsChanged' ? (
        <>
          <ul className="changes">
            {differences(before.columns, change.columns).map((sentence) => (
              <li key={sentence}>{sentence}</li>
            ))}
          </ul>
          <details className="definition-columns">
            <summary>The columns after this change</summary>
            <Columns columns={change.columns} />
          </details>
        </>
      ) : null}
    </>
  )
}

/**
 * The constraints and the indexes a reference was created with, each on a line: what kind of
 * thing it is, and which one in words. The entry of the creation holds them one on each line,
 * the kind first and then a colon.
 */
function CreatedWith({ detail }: { detail: string }) {
  return (
    <dl className="values created-with" aria-label="What it was created with">
      {detail.split('\n').map((line) => {
        const colon = line.indexOf(': ')
        return (
          <div key={line}>
            <dt>{colon < 0 ? 'With' : line.slice(0, colon)}</dt>
            <dd>{colon < 0 ? line : line.slice(colon + 2)}</dd>
          </div>
        )
      })}
    </dl>
  )
}

/** The columns of an entry, as a table: name, kind, whether it allows null, and comment. */
function Columns({ columns }: { columns: DefinitionColumn[] }) {
  return (
    <div className="panel">
      <table className="grid plain">
        <thead>
          <tr>
            <th scope="col">
              <span className="th-label">Name</span>
            </th>
            <th scope="col">
              <span className="th-label">Kind of value</span>
            </th>
            <th scope="col">
              <span className="th-label">Allows null</span>
            </th>
            <th scope="col">
              <span className="th-label">Comment</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {columns.map(({ column, keyPosition }) => (
            <tr key={column.name}>
              <td className="mono">
                {keyPosition !== null && <KeyIcon />} {column.name}
              </td>
              <td>{describe(column)}</td>
              <td>{column.isNullable ? 'Yes' : 'No'}</td>
              <td>{column.comment ?? <span className="muted">–</span>}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

const describe = (column: DefinitionColumn['column']) =>
  kindAndSize(column.dataKind, column.maxLength, column.precision, column.scale) + (column.isIdentity ? ', identity' : '')

/**
 * What a change did to the columns, a sentence for each column it touched, in the order of
 * the columns afterwards, with the ones it dropped last. A column is followed by the name it
 * had before, so one that was renamed is not taken for one dropped and another added.
 */
function differences(before: DefinitionColumn[], after: DefinitionColumn[]): string[] {
  const byName = new Map(before.map((entry) => [entry.column.name, entry]))
  const kept = new Set<string>()
  const sentences: string[] = []

  for (const { column, previousName } of after) {
    const was = previousName === null ? undefined : byName.get(previousName)
    if (was === undefined) {
      sentences.push(
        `Added ${column.name}, ${describe(column)}${column.isNullable ? '' : ', not null'}` +
          (column.comment ? `, with the comment “${column.comment}”.` : '.'),
      )
      continue
    }

    kept.add(was.column.name)
    const old = was.column
    const parts: string[] = []
    if (old.name !== column.name) {
      parts.push(`renamed to ${column.name}`)
    }

    if (describe(old) !== describe(column)) {
      parts.push(`became ${describe(column)}, from ${describe(old)}`)
    }

    if (old.isNullable !== column.isNullable) {
      parts.push(column.isNullable ? 'allows null from now on' : 'stopped allowing null')
    }

    if (old.comment !== column.comment) {
      parts.push(
        column.comment === null
          ? 'lost its comment'
          : old.comment === null
            ? `was given the comment “${column.comment}”`
            : `has the comment “${column.comment}” in place of “${old.comment}”`,
      )
    }

    if (parts.length > 0) {
      sentences.push(`${old.name} ${listed(parts)}.`)
    }
  }

  for (const { column } of before) {
    if (!kept.has(column.name)) {
      sentences.push(`Dropped ${column.name}, with every value it held.`)
    }
  }

  return sentences.length > 0 ? sentences : ['Nothing that is kept of the columns changed.']
}
