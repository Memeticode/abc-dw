import { useQuery } from '@tanstack/react-query'
import { useMemo, useState } from 'react'
import { kindAndSize } from '../../api/dataKinds'
import {
  listChanges,
  listRevisions,
  transformationKeys,
  type IncrementalPiece,
  type Transformation,
  type TransformationChange,
  type TransformationChangeKind,
  type TransformationColumn,
  type TransformationConstraint,
  type TransformationIndex,
  type TransformationRevision,
} from '../../api/transformations'
import { ErrorNote, Loading } from '../../components/Feedback'
import { Section } from '../../components/Section'
import { diffText } from '../../components/textDiff'
import { listed } from './changeText'
import { tagOf } from './incrementalTags'
import { TagChip } from './TagChip'
import { when } from './runText'
import { orderedBy } from './indexText'
import { ValidationHistory } from './ValidationHistory'

/**
 * How the transformation came to be what it is, in two parts that fold away: what was done
 * to its definition, and what was done to its validations.
 */
export function TransformationHistory({ transformation }: { transformation: Transformation }) {
  return (
    <div className="detail-body">
      <Section title="Definition">
        <DefinitionHistory transformation={transformation} />
      </Section>
      <Section title="Validation">
        <ValidationHistory transformation={transformation} />
      </Section>
    </div>
  )
}

/** One time something was done to a transformation, with what is known of it. */
interface Entry {
  key: string
  kind: TransformationChangeKind
  /**
   * What the transformation was called from then on. Null for a revision that was made
   * before changes were kept: what it was called then is not known.
   */
  called: { name: string | null; description: string | null } | null
  /** The revision it brought, with its SQL and its columns. Null for an entry that left the revision as it was. */
  revision: TransformationRevision | null
  /** The revision the transformation was at from then on. */
  revisionNumber: number
  at: string
  by: string | null
  comment: string | null
  /** The index an entry that added or dropped one is about. Null for an entry of another kind. */
  index: TransformationIndex | null
  /** The constraint an entry that added or dropped one is about. Null for an entry of another kind. */
  constraint: TransformationConstraint | null
  /** The transformations whose tables a change cleared, its own first. Empty for one that cleared none. */
  clearedTables: string[]
  /** Whether an index or a constraint was dropped by a change that cleared the table, which had no room for it. */
  wentWithClearing: boolean
  /** The tags it was given and the tags that were taken from it, by the names they had then. Empty for an entry that did neither. */
  tagsAdded: string[]
  tagsRemoved: string[]
}

/**
 * What was done to a transformation, the latest first, from what is kept of it: its changes,
 * each of which says which revision it was at from then on, and its revisions, which hold
 * the SQL and the columns.
 *
 * A transformation that was registered before changes were kept has revisions that are
 * older than its first entry. Each of those is an entry too: it was registered with the
 * first and changed to the others, by whoever made the revision and for the reason they gave.
 */
function entriesOf(changes: TransformationChange[], revisions: TransformationRevision[]): Entry[] {
  const byNumber = new Map(revisions.map((revision) => [revision.revision, revision]))
  const recorded = [...changes].reverse()
  const firstRecorded = recorded[0]?.revision ?? Number.POSITIVE_INFINITY

  const entries: Entry[] = revisions
    .filter((revision) => revision.revision < firstRecorded)
    .sort((one, other) => one.revision - other.revision)
    .map((revision) => ({
      key: `revision-${revision.revision}`,
      kind: revision.revision === 1 ? 'Registered' : 'Changed',
      called: null,
      revision,
      revisionNumber: revision.revision,
      at: revision.createdAt,
      by: revision.createdBy,
      comment: revision.comment,
      index: null,
      constraint: null,
      clearedTables: [],
      wentWithClearing: false,
      tagsAdded: [],
      tagsRemoved: [],
    }))

  for (const change of recorded) {
    // The first entry of all brought the revision it names, and so did one that names another than the entry before.
    const before = entries[entries.length - 1]
    const brought = before === undefined || before.revisionNumber !== change.revision
    entries.push({
      key: `change-${change.sequence}`,
      kind: change.kind,
      called: { name: change.name, description: change.description },
      revision: brought ? (byNumber.get(change.revision) ?? null) : null,
      revisionNumber: change.revision,
      at: change.changedAt,
      by: change.changedBy,
      comment: change.comment,
      index: change.index,
      constraint: change.constraint,
      clearedTables: change.clearedTables,
      wentWithClearing:
        (change.kind === 'IndexDropped' || change.kind === 'ConstraintDropped') &&
        changes.some((other) => other.clearedTables.length > 0 && other.changedAt === change.changedAt),
      tagsAdded: change.tagsAdded,
      tagsRemoved: change.tagsRemoved,
    })
  }

  return entries.reverse()
}

/**
 * What was done to the transformation's definition, the latest first: that it was
 * registered, and each change to it. A change that brought a revision shows the SQL and the
 * columns of it, and can set the SQL against what it was. A change to the name or the
 * description shows what it was called and what it is called.
 */
function DefinitionHistory({ transformation }: { transformation: Transformation }) {
  const { id, publication } = transformation
  const revisions = useQuery({
    // The revision is part of the key, so a change to the transformation is followed by its history.
    queryKey: transformationKeys.revisions(id, transformation.revision),
    queryFn: () => listRevisions(id),
  })
  const changes = useQuery({ queryKey: transformationKeys.changes(id), queryFn: () => listChanges(id) })
  const entries = useMemo(
    () => (revisions.data && changes.data ? entriesOf(changes.data, revisions.data) : []),
    [revisions.data, changes.data],
  )

  if (revisions.isPending || changes.isPending) {
    return <Loading label="Loading its history…" />
  }

  if (revisions.isError) {
    return <ErrorNote error={revisions.error} onRetry={() => revisions.refetch()} />
  }

  if (changes.isError) {
    return <ErrorNote error={changes.error} onRetry={() => changes.refetch()} />
  }

  const revisionOf = (number: number) => revisions.data.find((revision) => revision.revision === number) ?? null

  return (
    <>
      <p className="field-hint">
        Each time the transformation is registered or changed is kept, with who did it and why when that was said. A
        change to the SQL or the columns, and being given an identity key, makes a revision, and every revision is
        kept. A change to the name, the description, or the tags is kept as well and makes none, and so is an index
        or a constraint that is added to its table or dropped from it.
      </p>
      {entries.map((entry, index) => {
        // The list is the latest first, so the entry before one comes after it.
        const before = entries[index + 1] ?? null
        return (
          <ChangeEntry
            key={entry.key}
            entry={entry}
            before={before}
            revisionBefore={before === null ? null : revisionOf(before.revisionNumber)}
            isCurrent={entry.revision !== null && entry.revisionNumber === transformation.revision}
            isPublished={entry.revision !== null && publication !== null && publication.revision === entry.revisionNumber}
            startsOpen={index === 0}
          />
        )
      })}
    </>
  )
}

/** Tags by the names they had when something was done, without the colours they have now. */
function TagNames({ names }: { names: string[] }) {
  return (
    <span className="tag-list">
      {names.map((name) => (
        <TagChip key={name} name={name} color={null} />
      ))}
    </span>
  )
}

const kindLabels: Record<TransformationChangeKind, string> = {
  Existing: 'Already there',
  Registered: 'Registered',
  Changed: 'Changed',
  IndexAdded: 'Index added',
  IndexDropped: 'Index dropped',
  ConstraintAdded: 'Constraint added',
  ConstraintDropped: 'Constraint dropped',
  TagsChanged: 'Tags changed',
}

const kindClasses: Record<TransformationChangeKind, string> = {
  Existing: '',
  Registered: 'event-created',
  Changed: 'event-updated',
  IndexAdded: 'event-created',
  IndexDropped: 'event-deleted',
  ConstraintAdded: 'event-created',
  ConstraintDropped: 'event-deleted',
  TagsChanged: 'event-updated',
}

/** Whether two sets of columns are the same columns, in the same order and of the same kinds. */
const sameColumns = (one: TransformationColumn[], other: TransformationColumn[]) =>
  JSON.stringify(one) === JSON.stringify(other)

interface ChangeEntryProps {
  entry: Entry
  /** The entry before it, or null for the first. */
  before: Entry | null
  /** The revision the transformation was at before it, when that is kept. */
  revisionBefore: TransformationRevision | null
  /** Whether it brought the revision the transformation is at. */
  isCurrent: boolean
  /** Whether the table holds what the revision it brought produced. */
  isPublished: boolean
  startsOpen: boolean
}

function ChangeEntry({ entry, before, revisionBefore, isCurrent, isPublished, startsOpen }: ChangeEntryProps) {
  // The SQL of a change is set against what it was to begin with, since what changed is what the entry is about.
  const [comparing, setComparing] = useState(true)
  const { revision, called } = entry
  const sqlBefore = revision !== null && revisionBefore !== null ? revisionBefore.sql : null
  const sqlChanged = revision !== null && sqlBefore !== null && sqlBefore !== revision.sql
  const parts = useMemo(
    () => (comparing && revision !== null && sqlBefore !== null && sqlBefore !== revision.sql ? diffText(sqlBefore, revision.sql) : null),
    [comparing, revision, sqlBefore],
  )

  // Its incremental SQL, set against what the revision before had: every tag either of them has a piece for.
  const piecesNow = revision?.incremental ?? []
  const piecesBefore = revision !== null ? (revisionBefore?.incremental ?? null) : null
  const pieceNames = [...new Set([...piecesNow, ...(piecesBefore ?? [])].map((piece) => piece.name ?? ''))]
  const pieceOf = (pieces: IncrementalPiece[] | null, name: string) =>
    pieces?.find((piece) => (piece.name ?? '') === name)?.sql ?? null
  const piecesChanged =
    revision !== null && piecesBefore !== null && pieceNames.some((name) => pieceOf(piecesNow, name) !== pieceOf(piecesBefore, name))

  const columnsBefore = revision !== null ? (revisionBefore?.columns ?? null) : null
  const columnsChanged =
    revision !== null && revision.columns !== null && columnsBefore !== null && !sameColumns(columnsBefore, revision.columns)
  const added = (name: string) => columnsBefore !== null && !columnsBefore.some((column) => column.name === name)

  // An entry about an index says nothing of what the transformation is called or of its definition.
  const isOfAnIndex = entry.kind === 'IndexAdded' || entry.kind === 'IndexDropped'

  // Neither does an entry about a constraint.
  const isOfAConstraint = entry.kind === 'ConstraintAdded' || entry.kind === 'ConstraintDropped'

  // An identity key is given by one revision, and every revision after it has it.
  const identityColumn = revision?.identityColumn ?? null
  const keyed = identityColumn !== null && revisionBefore !== null && revisionBefore.identityColumn === null

  // What it was called is set against the entry before only when both say what it was called.
  const calledBefore = before?.called ?? null
  const fields =
    called === null
      ? []
      : [
          { label: 'Name', said: 'the name', was: calledBefore?.name ?? null, is: called.name },
          { label: 'Description', said: 'the description', was: calledBefore?.description ?? null, is: called.description },
        ]
  const renamed = calledBefore === null ? [] : fields.filter((field) => field.was !== field.is)

  // The first that says what it was called says what it had of a name and a description, and nothing of what it had none of.
  const first = calledBefore === null ? fields.filter((field) => field.is !== null) : []
  const changed = [
    ...renamed.map((field) => field.said),
    sqlChanged ? 'the SQL' : '',
    piecesChanged ? 'the incremental SQL' : '',
    columnsChanged ? 'the columns' : '',
    keyed ? 'the identity key' : '',
    entry.tagsAdded.length + entry.tagsRemoved.length > 0 ? 'the tags' : '',
  ].filter((each) => each !== '')

  return (
    <details className="panel revision" open={startsOpen}>
      <summary>
        <span className="revision-title">
          <span className={`badge ${kindClasses[entry.kind]}`}>{kindLabels[entry.kind]}</span>
          {entry.kind === 'Changed' && changed.length > 0 && <span>{listed(changed)}</span>}
          {entry.index !== null && (
            <span>
              ordered by <span className="mono">{orderedBy(entry.index.columns)}</span>
            </span>
          )}
          {entry.constraint !== null && <span>{entry.constraint.description}</span>}
          {entry.clearedTables.length > 0 && <span className="badge warn">Table cleared</span>}
          {revision !== null && <strong>Revision {entry.revisionNumber}</strong>}
          {isCurrent && <span className="badge ok">Current</span>}
          {isPublished && <span className="badge">In the table</span>}
        </span>
        <span className="muted">
          {when(entry.at)}
          {entry.by && <> · {entry.by}</>}
        </span>
      </summary>

      <div className="revision-body">
        {entry.comment && <p className="revision-comment">{entry.comment}</p>}

        {entry.kind === 'Existing' && (
          <p className="muted">
            It was registered before changes were kept, so what it was called until then is not known. This is what it
            was called when they began to be kept, at the revision it was at.
          </p>
        )}

        {entry.clearedTables.length > 0 && (
          <p className="muted">
            The table could not take this change with its rows in it, so it was cleared and made again
            {entry.clearedTables.length > 1 &&
              `, and so were the tables of ${listed(entry.clearedTables.slice(1))}, whose rows referred to its rows`}
            . {entry.clearedTables.length > 1 ? 'They stayed' : 'It stayed'} empty until refreshed.
          </p>
        )}

        {isOfAnIndex ? (
          <p className="muted">
            {entry.kind === 'IndexAdded'
              ? 'The table of the transformation was given an index. Its rows and its definition stayed as they were.'
              : entry.wentWithClearing
                ? 'The index went with the change that cleared the table, whose columns left no room for it.'
                : 'An index was taken away from the table of the transformation. Its rows and its definition stayed as they were.'}
          </p>
        ) : isOfAConstraint ? (
          <p className="muted">
            {entry.kind === 'ConstraintAdded'
              ? 'The table of the transformation was given a constraint: from then on a refresh whose rows would break it fails. Its rows and its definition stayed as they were.'
              : entry.wentWithClearing
                ? 'The constraint went with the change that cleared the table, whose columns left no room for it.'
                : 'A constraint was taken away from the table of the transformation. Its rows and its definition stayed as they were.'}
          </p>
        ) : calledBefore !== null ? (
          renamed.length > 0 && (
            <dl className="values">
              {renamed.map((field) => (
                <div key={field.label}>
                  <dt>{field.label}</dt>
                  <dd>
                    <span className={`old${field.was === null ? ' null' : ''}`}>{field.was ?? 'none'}</span>
                    <span aria-label="changed to"> → </span>
                    <span className={field.is === null ? 'null' : undefined}>{field.is ?? 'none'}</span>
                  </dd>
                </div>
              ))}
            </dl>
          )
        ) : (
          first.length > 0 && (
            <dl className="values">
              {first.map((field) => (
                <div key={field.label}>
                  <dt>{field.label}</dt>
                  <dd>{field.is}</dd>
                </div>
              ))}
            </dl>
          )
        )}

        {/* The tags are named as they were called then: a tag may have another name since, or be deleted. */}
        {entry.tagsAdded.length + entry.tagsRemoved.length > 0 && (
          <dl className="values tag-changes">
            {entry.tagsAdded.length > 0 && (
              <div>
                <dt>Tags given</dt>
                <dd>
                  <TagNames names={entry.tagsAdded} />
                </dd>
              </div>
            )}
            {entry.tagsRemoved.length > 0 && (
              <div>
                <dt>Tags taken</dt>
                <dd>
                  <TagNames names={entry.tagsRemoved} />
                </dd>
              </div>
            )}
          </dl>
        )}

        {entry.kind === 'Changed' &&
          calledBefore !== null &&
          revision === null &&
          renamed.length === 0 &&
          entry.tagsAdded.length + entry.tagsRemoved.length === 0 && <p className="muted">Nothing of it was changed.</p>}

        {revision !== null && (
          <>
            <div className="revision-heading">
              <h3>SQL</h3>
              {revisionBefore !== null &&
                (sqlChanged ? (
                  <label className="revision-compare">
                    <input type="checkbox" checked={comparing} onChange={(event) => setComparing(event.target.checked)} />
                    Compare with revision {revisionBefore.revision}
                  </label>
                ) : (
                  <span className="muted">The same as in revision {revisionBefore.revision}</span>
                ))}
            </div>
            {parts === null ? (
              <pre className="sql-text">{revision.sql}</pre>
            ) : (
              <>
                <pre className="sql-text sql-diff">
                  {parts.map((part, index) =>
                    part.kind === 'same' ? (
                      part.text
                    ) : part.kind === 'removed' ? (
                      <del key={index}>{part.text}</del>
                    ) : (
                      <ins key={index}>{part.text}</ins>
                    ),
                  )}
                </pre>
                <p className="field-hint">
                  <del className="sql-diff-key">Struck through</del> was in revision {revisionBefore?.revision} and is gone.{' '}
                  <ins className="sql-diff-key">Underlined</ins> is new in revision {revision.revision}.
                </p>
              </>
            )}

            {pieceNames.length > 0 && (
              <>
                <div className="revision-heading">
                  <h3>Incremental SQL</h3>
                  {revisionBefore !== null && !piecesChanged && (
                    <span className="muted">The same as in revision {revisionBefore.revision}</span>
                  )}
                </div>
                {pieceNames.map((name) => {
                  const now = pieceOf(piecesNow, name)
                  const was = pieceOf(piecesBefore, name)
                  return (
                    <div className="incremental-piece-shown" key={name}>
                      <span className="mono">{tagOf(name)}</span>
                      {now === null ? (
                        <span className="muted"> · taken away in this revision</span>
                      ) : (
                        piecesBefore !== null && was === null && <span className="muted"> · new in this revision</span>
                      )}
                      <pre className="sql-text sql-diff">
                        {now === null ? (
                          <del>{was}</del>
                        ) : comparing && was !== null && was !== now ? (
                          diffText(was, now).map((part, index) =>
                            part.kind === 'same' ? (
                              part.text
                            ) : part.kind === 'removed' ? (
                              <del key={index}>{part.text}</del>
                            ) : (
                              <ins key={index}>{part.text}</ins>
                            ),
                          )
                        ) : (
                          now
                        )}
                      </pre>
                    </div>
                  )
                })}
              </>
            )}

            <h3>Columns</h3>
            {revision.columns === null ? (
              <p className="muted">
                The columns of this revision were not recorded: it was made before the columns of each revision were kept.
              </p>
            ) : (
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
                    {identityColumn !== null && (
                      <tr>
                        <td>
                          <span className="mono">{identityColumn}</span>
                          <span className="badge identity-key">Identity key</span>
                          {keyed && <span className="badge ok revision-added">Added</span>}
                        </td>
                        <td>Int64, numbered by the database</td>
                        <td>Yes</td>
                        <td></td>
                      </tr>
                    )}
                    {revision.columns.map((column) => (
                      <tr key={column.name}>
                        <td className="mono">
                          {column.name}
                          {added(column.name) && <span className="badge ok revision-added">Added</span>}
                        </td>
                        <td>{kindAndSize(column.dataKind, column.maxLength, column.precision, column.scale)}</td>
                        <td>{column.isNullable ? 'No' : 'Yes'}</td>
                        <td>{revision.mergeKeyColumns.includes(column.name) ? 'Yes' : ''}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </>
        )}
      </div>
    </details>
  )
}
