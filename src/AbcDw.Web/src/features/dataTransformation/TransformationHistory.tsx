import { useQuery } from '@tanstack/react-query'
import { useMemo, useState } from 'react'
import { kindAndSize } from '../../api/dataKinds'
import {
  listRevisions,
  transformationKeys,
  type Transformation,
  type TransformationRevision,
} from '../../api/transformations'
import { ErrorNote, Loading } from '../../components/Feedback'
import { when } from './runText'
import { diffSql } from './sqlDiff'

/**
 * How the transformation came to be what it is: its revisions, the newest first, each with
 * the SQL and the columns it had. A revision can be set against the one before it, which
 * shows what was taken out and what was put in.
 */
export function TransformationHistory({ transformation }: { transformation: Transformation }) {
  const { id, publication } = transformation
  const revisions = useQuery({
    // The revision is part of the key, so a change to the transformation is followed by its history.
    queryKey: transformationKeys.revisions(id, transformation.revision),
    queryFn: () => listRevisions(id),
  })

  if (revisions.isPending) {
    return <Loading label="Loading its history…" />
  }

  if (revisions.isError) {
    return (
      <div className="pad">
        <ErrorNote error={revisions.error} onRetry={() => revisions.refetch()} />
      </div>
    )
  }

  return (
    <div className="detail-body">
      <p className="field-hint">
        Each change to the SQL or the columns makes a revision, and every revision is kept. A change to the name or
        the description makes none and is not kept.
      </p>
      {revisions.data.map((revision, index) => (
        <Revision
          key={revision.revision}
          revision={revision}
          // The list is the newest first, so the one before a revision comes after it.
          previous={revisions.data[index + 1] ?? null}
          isCurrent={revision.revision === transformation.revision}
          isPublished={publication !== null && publication.revision === revision.revision}
          startsOpen={index === 0}
        />
      ))}
    </div>
  )
}

interface RevisionProps {
  revision: TransformationRevision
  /** The revision before it, or null for the first. */
  previous: TransformationRevision | null
  isCurrent: boolean
  /** Whether the table holds what this revision produced. */
  isPublished: boolean
  startsOpen: boolean
}

function Revision({ revision, previous, isCurrent, isPublished, startsOpen }: RevisionProps) {
  const [comparing, setComparing] = useState(false)
  const sqlChanged = previous !== null && previous.sql !== revision.sql
  const parts = useMemo(
    () => (comparing && previous !== null ? diffSql(previous.sql, revision.sql) : null),
    [comparing, previous, revision.sql],
  )
  const before = previous?.columns ?? null
  const added = (name: string) => before !== null && !before.some((column) => column.name === name)

  return (
    <details className="panel revision" open={startsOpen}>
      <summary>
        <span className="revision-title">
          <strong>Revision {revision.revision}</strong>
          {isCurrent && <span className="badge ok">Current</span>}
          {isPublished && <span className="badge">In the table</span>}
        </span>
        <span className="muted">
          {when(revision.createdAt)}
          {revision.createdBy && <> · {revision.createdBy}</>}
          {previous === null && <> · registered</>}
        </span>
      </summary>

      <div className="revision-body">
        {revision.comment && <p className="revision-comment">{revision.comment}</p>}

        <div className="revision-heading">
          <h3>SQL</h3>
          {previous !== null &&
            (sqlChanged ? (
              <label className="revision-compare">
                <input type="checkbox" checked={comparing} onChange={(event) => setComparing(event.target.checked)} />
                Compare with revision {previous.revision}
              </label>
            ) : (
              <span className="muted">The same as in revision {previous.revision}</span>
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
              <del className="sql-diff-key">Struck through</del> was in revision {previous?.revision} and is gone.{' '}
              <ins className="sql-diff-key">Underlined</ins> is new in revision {revision.revision}.
            </p>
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
                  <th scope="col"><span className="th-label">Part of the ID</span></th>
                </tr>
              </thead>
              <tbody>
                {revision.columns.map((column) => (
                  <tr key={column.name}>
                    <td className="mono">
                      {column.name}
                      {added(column.name) && <span className="badge ok revision-added">Added</span>}
                    </td>
                    <td>{kindAndSize(column.dataKind, column.maxLength, column.precision, column.scale)}</td>
                    <td>{column.isNullable ? 'No' : 'Yes'}</td>
                    <td>{revision.idColumns.includes(column.name) ? 'Yes' : ''}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </details>
  )
}
