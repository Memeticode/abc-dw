import { useQuery } from '@tanstack/react-query'
import {
  dataSourceKeys,
  getDatasetColumnComments,
  getDatasetDescriptions,
  type Dataset,
  type DatasetColumnComment,
} from '../../api/dataSources'
import { ErrorNote, Loading } from '../../components/Feedback'
import { Section } from '../../components/Section'
import { formatMoment } from '../referenceData/values'
import { DescriptionHistory } from './DescriptionHistory'

/** What was done to a dataset that is kept: each revision of its description, and of the users' comments on its columns. */
export function DatasetHistory({ dataset }: { dataset: Dataset }) {
  return (
    <div className="detail-body">
      <Section title="Description">
        <DescriptionHistory
          queryKey={dataSourceKeys.datasetDescriptions(dataset.sourceId, dataset.id)}
          read={() => getDatasetDescriptions(dataset.sourceId, dataset.id)}
          noun="dataset"
        />
      </Section>
      <Section title="Column comments">
        <CommentHistory dataset={dataset} />
      </Section>
    </div>
  )
}

type RevisionKind = 'added' | 'changed' | 'removed'

const kindLabels: Record<RevisionKind, string> = {
  added: 'Comment added',
  changed: 'Comment changed',
  removed: 'Comment removed',
}

const kindClasses: Record<RevisionKind, string> = {
  added: 'event-created',
  changed: 'event-updated',
  removed: 'event-deleted',
}

/**
 * Every revision of the users' comments on the columns of a dataset, the latest first, with who
 * made it, when, and why. The comments the source keeps are read as they are, and none of their
 * history is kept here.
 */
export function CommentHistory({ dataset }: { dataset: Dataset }) {
  const revisions = useQuery({
    queryKey: dataSourceKeys.datasetColumnComments(dataset.sourceId, dataset.id),
    queryFn: () => getDatasetColumnComments(dataset.sourceId, dataset.id),
  })

  if (revisions.isPending) {
    return <Loading label="Loading the revisions of the comments…" />
  }

  if (revisions.isError) {
    return <ErrorNote error={revisions.error} onRetry={() => revisions.refetch()} />
  }

  if (revisions.data.length === 0) {
    return (
      <p className="muted">
        No column of this dataset has been given a user comment yet. One is given on the Definition tab, and each
        change to it is kept here.
      </p>
    )
  }

  // What a column's comment said before a revision is what the revision before it said.
  const textOf = new Map(revisions.data.map((revision) => [`${revision.column}/${revision.revision}`, revision.text]))
  return (
    <ol className="timeline">
      {revisions.data.map((revision) => (
        <li key={`${revision.column}/${revision.revision}`}>
          <Entry revision={revision} before={textOf.get(`${revision.column}/${revision.revision - 1}`) ?? null} />
        </li>
      ))}
    </ol>
  )
}

/** One revision of a column's comment: what it did, to which column, when, by whom, and why. */
function Entry({ revision, before }: { revision: DatasetColumnComment; before: string | null }) {
  const kind: RevisionKind = revision.text === null ? 'removed' : before === null ? 'added' : 'changed'
  return (
    <>
      <div className="timeline-head">
        <span className={`badge ${kindClasses[kind]}`}>{kindLabels[kind]}</span>
        <span className="mono">{revision.column}</span>
        <time dateTime={revision.changedAt} title={revision.changedAt}>
          {formatMoment(revision.changedAt)}
        </time>
        <span className="muted">by {revision.changedBy ?? 'someone unknown'}</span>
      </div>
      {revision.comment && <p className="timeline-comment">{revision.comment}</p>}
      <ul className="changes comment-changes">
        <li>
          {revision.text === null
            ? before === null
              ? `${revision.column} lost its comment.`
              : ended(`${revision.column} lost its comment “${before}”`)
            : before === null
              ? ended(`${revision.column} was given the comment “${revision.text}”`)
              : ended(`${revision.column} has the comment “${revision.text}” in place of “${before}”`)}
        </li>
      </ul>
    </>
  )
}

/** A sentence that ends in a quotation, with a full stop unless what is quoted ends one already. */
const ended = (sentence: string) => (/[.!?]”$/.test(sentence) ? sentence : `${sentence}.`)
