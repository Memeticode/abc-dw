// How moments, durations, and what a run was asked for are put in words.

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
