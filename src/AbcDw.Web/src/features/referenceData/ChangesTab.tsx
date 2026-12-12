import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { getChanges, queryKeys, type Reference } from '../../api/references'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { KeyIcon } from '../../components/icons'
import { Pager } from '../../components/Pager'
import { EventBadge } from './ChangeTimeline'
import { ValueCell } from './ValueField'
import { formatMoment, isNumeric, readChanges } from './values'

/** The history of the rows of a reference, as its History tab shows it: every change that was made to them, newest first. */
export function ChangesTab({ reference }: { reference: Reference }) {
  const [pageSize, setPageSize] = useState(50)
  const [page, setPage] = useState(0)

  const changes = useQuery({
    queryKey: queryKeys.changes(reference, pageSize, page * pageSize),
    queryFn: () => getChanges(reference.id, pageSize, page * pageSize),
    placeholderData: keepPreviousData,
  })
  const read = changes.data ? readChanges(changes.data) : null

  return (
    <div className="panel row-changes">
      {changes.isPending ? (
        <Loading label="Loading changes…" />
      ) : changes.isError ? (
        <div className="pad">
          <ErrorNote error={changes.error} onRetry={() => changes.refetch()} />
        </div>
      ) : !read || read.changes.length === 0 ? (
        <EmptyState title="Nothing has been changed yet">
          Every row that is added, changed, or removed is listed here, with who did it and why.
        </EmptyState>
      ) : (
        <div className={`table-wrap${changes.isPlaceholderData ? ' stale' : ''}`}>
          <table className="grid">
            <thead>
              <tr>
                <th scope="col">
                  <span className="th-label">When</span>
                </th>
                <th scope="col">
                  <span className="th-label">Change</span>
                </th>
                <th scope="col">
                  <span className="th-label">By</span>
                </th>
                <th scope="col">
                  <span className="th-label">Comment</span>
                </th>
                {read.columns.map((column) => (
                  <th key={column.name} scope="col" className={isNumeric(column.dataKind) ? 'num' : undefined}>
                    <span className="th-label">
                      {reference.keyColumns.includes(column.name) && <KeyIcon />}
                      <span>{column.name}</span>
                      <span className="th-kind">{column.dataKind}</span>
                    </span>
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {read.changes.map((change) => (
                <tr key={change.id}>
                  <td>
                    <time dateTime={change.at} title={change.at}>
                      {formatMoment(change.at)}
                    </time>
                  </td>
                  <td>
                    <EventBadge event={change.event} />
                  </td>
                  <td className={change.by === null ? 'null' : undefined}>{change.by ?? 'unknown'}</td>
                  <td title={change.comment && change.comment.length > 40 ? change.comment : undefined}>
                    {change.comment}
                  </td>
                  {read.columns.map((column) => (
                    <ValueCell key={column.name} column={column} value={change.values[column.name]} />
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {changes.data && (
        <Pager
          page={page}
          pageSize={pageSize}
          total={changes.data.totalRowCount}
          noun="changes"
          onPage={setPage}
          onPageSize={(size) => {
            setPageSize(size)
            setPage(0)
          }}
        />
      )}
    </div>
  )
}
