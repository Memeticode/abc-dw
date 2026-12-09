import { useQuery } from '@tanstack/react-query'
import { getRowHistory, queryKeys, type Reference, type RowValues } from '../../api/references'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { ChangeTimeline } from './ChangeTimeline'
import { describeKey, keyOf, readChanges } from './values'

/** How many of a row's latest changes are read. */
const historyLimit = 100

interface HistoryDialogProps {
  reference: Reference
  row: RowValues
  onClose: () => void
}

/** Shows what was changed in one row, when, by whom, and why, newest first. */
export function HistoryDialog({ reference, row, onClose }: HistoryDialogProps) {
  const key = keyOf(reference, row)
  const history = useQuery({
    queryKey: queryKeys.history(reference, key),
    queryFn: () => getRowHistory(reference.id, key, historyLimit),
  })

  const read = history.data ? readChanges(history.data) : null
  const total = history.data?.totalRowCount ?? 0

  return (
    <Dialog title={`History of ${describeKey(key)}`} placement="side" onClose={onClose}>
      <div className="dialog-body">
        {history.isPending && <Loading label="Loading the history…" />}
        {history.isError && <ErrorNote error={history.error} onRetry={() => history.refetch()} />}
        {read && read.changes.length === 0 && <p className="muted">No change to this row has been recorded.</p>}
        {read && read.changes.length > 0 && (
          <>
            <ChangeTimeline columns={read.columns} changes={read.changes} hasOlder={total > read.changes.length} />
            {total > read.changes.length && (
              <p className="muted">
                These are the latest {read.changes.length} of {total.toLocaleString()} changes. The History tab
                has all of them.
              </p>
            )}
          </>
        )}
      </div>
    </Dialog>
  )
}
