import { useQuery } from '@tanstack/react-query'
import { useMemo, useState } from 'react'
import { getReportHistory, reportKeys, type ReportRevision } from '../../api/reports'
import { ErrorNote, Loading } from '../../components/Feedback'
import { diffText } from '../../components/textDiff'
import { when } from '../dataTransformation/runText'

const changeClasses: Record<ReportRevision['change'], string> = {
  Registered: 'event-created',
  Changed: 'event-updated',
  Removed: 'event-deleted',
}

/** What an entry said, as it is written: the same report always gives the same text, so two can be set against each other. */
const textOf = (entry: ReportRevision) => (entry.definition === null ? null : JSON.stringify(entry.definition, null, 2))

/** One entry: what was done, by whom, when and why, and what the report said from then on, set against what it said before. */
function Entry({ entry, before, startsOpen }: { entry: ReportRevision; before: ReportRevision | null; startsOpen: boolean }) {
  const [comparing, setComparing] = useState(true)
  const text = textOf(entry)
  const textBefore = before === null ? null : textOf(before)
  const changed = text !== null && textBefore !== null && text !== textBefore
  const parts = useMemo(
    () => (comparing && text !== null && textBefore !== null && text !== textBefore ? diffText(textBefore, text) : null),
    [comparing, text, textBefore],
  )

  return (
    <details className="panel revision" open={startsOpen}>
      <summary>
        <span className="revision-title">
          <span className={`badge ${changeClasses[entry.change]}`}>{entry.change}</span>
          <strong>Revision {entry.revision}</strong>
        </span>
        <span className="muted">
          {when(entry.changedAt)}
          {entry.changedBy && <> · {entry.changedBy}</>}
        </span>
      </summary>

      <div className="revision-body">
        {entry.comment && <p className="revision-comment">{entry.comment}</p>}
        {text === null ? (
          <p className="muted">It was removed. What it said until then is in the entry before.</p>
        ) : (
          <>
            <div className="revision-heading">
              <h3>What it said from then on</h3>
              {before !== null &&
                textBefore !== null &&
                (changed ? (
                  <label className="revision-compare">
                    <input type="checkbox" checked={comparing} onChange={(event) => setComparing(event.target.checked)} />
                    Compare with revision {before.revision}
                  </label>
                ) : (
                  <span className="muted">The same as in revision {before.revision}</span>
                ))}
            </div>
            {parts === null ? (
              <pre className="sql-text">{text}</pre>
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
                  <del className="sql-diff-key">Struck through</del> was in revision {before?.revision} and is gone.{' '}
                  <ins className="sql-diff-key">Underlined</ins> is new in revision {entry.revision}.
                </p>
              </>
            )}
          </>
        )}
      </div>
    </details>
  )
}

/**
 * What was done to a report: each time it was registered, changed, or removed, the latest
 * first, with who did it, when and why, and what it said from then on, set against what it
 * said before.
 */
export function ReportHistory({ id }: { id: string }) {
  const history = useQuery({ queryKey: reportKeys.history(id), queryFn: () => getReportHistory(id) })

  return (
    <div className="tab-content scroll">
      {history.isPending ? (
        <Loading label="Reading the history…" />
      ) : history.isError ? (
        <ErrorNote error={history.error} onRetry={() => history.refetch()} />
      ) : (
        history.data.map((entry, index) => (
          <Entry key={entry.revision} entry={entry} before={history.data[index + 1] ?? null} startsOpen={index === 0} />
        ))
      )}
    </div>
  )
}
