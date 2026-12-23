import type { RefreshCoverage, RefreshExecution, RefreshScope, ReloadReason } from '../../api/transformations'

// How moments, durations, counts of rows, and what a run was asked for are put in words.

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
export function scopeText(scope: RefreshScope, requested: string[]): string {
  if (scope === 'All') return 'Everything'
  const what = requested.join(', ')
  const one = requested.length === 1
  switch (scope) {
    case 'SelectedWithUpstream':
      return `${what}, with ${one ? 'its' : 'their'} dependencies`
    case 'SelectedWithDownstream':
      return `${what}, with what depends on ${one ? 'it' : 'them'}`
    case 'SelectedWithUpstreamAndDownstream':
      return `${what}, with ${one ? 'its' : 'their'} dependencies and what depends on ${one ? 'it' : 'them'}`
    default:
      return what
  }
}

/** How many of the transformations a run covers, as it is shown. */
export const coverageText: Record<RefreshCoverage, string> = { All: 'All', Some: 'Some', Single: 'Single' }

/** Why a transformation was reloaded in an incremental run, in a few words and as a sentence. */
export const reloadReasonText: Record<ReloadReason, { short: string; sentence: string }> = {
  NoIncrementalSql: {
    short: 'no incremental SQL',
    sentence: 'It was reloaded because it has no incremental SQL.',
  },
  EmptyTable: {
    short: 'its table was empty',
    sentence: 'It was reloaded because its table held no rows: an incremental refresh adds to what a table holds.',
  },
  DefinitionChanged: {
    short: 'its definition changed',
    sentence:
      'It was reloaded because its definition was changed since its table was last published, so rows the table held may no longer be what it returns.',
  },
}

/** A count of rows as it is shown, or a dash for one that was not taken. */
export function rowCount(rows: number | null): string {
  return rows === null ? '–' : rows.toLocaleString()
}

/**
 * What a load did with the rows it read, in a few words: how many it added to the table, how
 * many of the table's it changed, and how many it deleted because the input no longer returns
 * them. Nothing for a load that did not say.
 */
export function loadText(execution: RefreshExecution): string {
  const { rowsAdded: added, rowsChanged: changed } = execution
  if (added === null || changed === null) return ''

  // A load that was recorded before deleted rows were counted deleted none.
  const deleted = execution.rowsDeleted ?? 0
  if (added === 0 && changed === 0 && deleted === 0) return 'nothing new'
  return [
    added > 0 ? `${added.toLocaleString()} added` : '',
    changed > 0 ? `${changed.toLocaleString()} changed` : '',
    deleted > 0 ? `${deleted.toLocaleString()} deleted` : '',
  ]
    .filter((part) => part !== '')
    .join(', ')
}
