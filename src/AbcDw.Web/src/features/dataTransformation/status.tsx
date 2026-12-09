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

/** A moment as the user's clock shows it, or a dash for one that has not come. */
export function when(moment: string | null): string {
  return moment === null ? '–' : new Date(moment).toLocaleString()
}

/** How long something took, from when it started to when it ended, in words. */
export function took(startedAt: string | null, completedAt: string | null): string {
  if (startedAt === null || completedAt === null) return '–'
  const seconds = Math.max(0, (new Date(completedAt).getTime() - new Date(startedAt).getTime()) / 1000)
  if (seconds < 1) return 'under a second'
  if (seconds < 90) return `${Math.round(seconds)} s`
  return `${Math.round(seconds / 60)} min`
}

/** What a run was asked to refresh, in words. */
export function scopeText(scope: 'Selected' | 'SelectedWithUpstream' | 'All', requested: string[]): string {
  if (scope === 'All') return 'Everything'
  const what = requested.join(', ')
  return scope === 'SelectedWithUpstream' ? `${what}, with what it reads` : what
}
