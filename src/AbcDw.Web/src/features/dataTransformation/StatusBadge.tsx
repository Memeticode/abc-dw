import type { RefreshStatus } from '../../api/transformations'

const classOf: Record<RefreshStatus, string> = {
  Pending: '',
  Running: 'event-updated',
  Succeeded: 'ok',
  Failed: 'danger',
  Skipped: 'warn',
  Cancelled: 'warn',
  Interrupted: 'danger',
}

/** How a run or an execution stands, as a badge. */
export function StatusBadge({ status }: { status: RefreshStatus }) {
  return <span className={`badge ${classOf[status]}`}>{status}</span>
}
