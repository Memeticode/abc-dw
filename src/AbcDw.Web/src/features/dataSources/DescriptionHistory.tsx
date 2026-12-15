import { useQuery } from '@tanstack/react-query'
import type { DescriptionRevision } from '../../api/dataSources'
import { ErrorNote, Loading } from '../../components/Feedback'
import { formatMoment } from '../referenceData/values'

type RevisionKind = 'added' | 'changed' | 'removed'

const kindLabels: Record<RevisionKind, string> = {
  added: 'Description added',
  changed: 'Description changed',
  removed: 'Description removed',
}

const kindClasses: Record<RevisionKind, string> = {
  added: 'event-created',
  changed: 'event-updated',
  removed: 'event-deleted',
}

interface DescriptionHistoryProps {
  /** The key the revisions are kept under once they are read. */
  queryKey: readonly unknown[]
  /** Reads every revision of the description, the latest first. */
  read: () => Promise<DescriptionRevision[]>
  /** What is described, as a word in sentences, such as `source` or `dataset`. */
  noun: string
}

/**
 * Every revision of the description of a source or a dataset, the latest first: what it said
 * before and after, when, by whom, and why.
 */
export function DescriptionHistory({ queryKey, read, noun }: DescriptionHistoryProps) {
  const revisions = useQuery({ queryKey, queryFn: read })

  if (revisions.isPending) {
    return <Loading label="Loading the revisions of the description…" />
  }

  if (revisions.isError) {
    return <ErrorNote error={revisions.error} onRetry={() => revisions.refetch()} />
  }

  if (revisions.data.length === 0) {
    return (
      <p className="muted">
        This {noun} has not been described yet. A description is given on its Definition tab, and each change to it is
        kept here.
      </p>
    )
  }

  // What the description said before a revision is what the revision before it said.
  const said = new Map(revisions.data.map((revision) => [revision.revision, revision.description]))
  return (
    <ol className="timeline">
      {revisions.data.map((revision) => (
        <li key={revision.revision}>
          <Entry revision={revision} before={said.get(revision.revision - 1) ?? null} />
        </li>
      ))}
    </ol>
  )
}

/** One revision of a description: what it did, when, by whom, and why, with what it said before and after. */
function Entry({ revision, before }: { revision: DescriptionRevision; before: string | null }) {
  const kind: RevisionKind = revision.description === null ? 'removed' : before === null ? 'added' : 'changed'
  return (
    <>
      <div className="timeline-head">
        <span className={`badge ${kindClasses[kind]}`}>{kindLabels[kind]}</span>
        <time dateTime={revision.changedAt} title={revision.changedAt}>
          {formatMoment(revision.changedAt)}
        </time>
        <span className="muted">by {revision.changedBy ?? 'someone unknown'}</span>
      </div>
      {revision.comment && <p className="timeline-comment">{revision.comment}</p>}
      <dl className="values description-values">
        <div>
          <dt>Before</dt>
          <dd className={before === null ? 'null' : 'was'}>{before ?? 'none'}</dd>
        </div>
        <div>
          <dt>After</dt>
          <dd className={revision.description === null ? 'null' : undefined}>{revision.description ?? 'none'}</dd>
        </div>
      </dl>
    </>
  )
}
