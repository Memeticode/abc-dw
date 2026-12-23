import type { RefreshSchedule, RefreshScheduleChange, RefreshScheduleOutcome } from '../../api/refreshSchedules'
import { formatMoment } from '../referenceData/values'

// How a schedule of refreshes is said in words: what it refreshes, what came of a moment it
// was due, a moment in the schedule's own time zone, and what a change to it changed.

/** What a schedule refreshes and how, in words. */
export function refreshesText(
  schedule: Pick<RefreshSchedule, 'all' | 'transformationIds' | 'withUpstream' | 'withDownstream' | 'type'>,
) {
  const how = schedule.type === 'Reload' ? 'by a reload' : 'incrementally'
  if (schedule.all) {
    return `Every transformation, ${how}`
  }

  const along = [schedule.withUpstream ? 'what they read' : '', schedule.withDownstream ? 'what reads them' : '']
    .filter((part) => part !== '')
    .join(' and ')
  const named = schedule.transformationIds.join(', ')
  return `${along === '' ? named : `${named}, with ${along}`}, ${how}`
}

/** What came of a moment, in a word or two, and how it is to look. */
export const outcomeSays: Record<RefreshScheduleOutcome, { label: string; look: string }> = {
  Started: { label: 'Started', look: 'ok' },
  StartedLate: { label: 'Started late', look: 'warn' },
  Waiting: { label: 'Waiting', look: '' },
  Skipped: { label: 'Skipped', look: 'warn' },
  NotStarted: { label: 'Not started', look: 'danger' },
}

/**
 * A moment in the time of a schedule's time zone, which is the time its expression names: six
 * in the morning in Oslo is said as six, wherever it is read. A zone the browser does not
 * know leaves the moment in the reader's own time.
 */
export function momentIn(iso: string, timeZone: string): string {
  try {
    return new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short', timeZone }).format(new Date(iso))
  } catch {
    return formatMoment(iso)
  }
}

/** What an entry in the record of a schedule changed, in words, given the entry before it when there is one. */
export function changeSays(change: RefreshScheduleChange, before: RefreshScheduleChange | undefined): string[] {
  const now = change.schedule
  const when = now.says ?? `${now.cron} (${now.timeZone})`
  if (before === undefined) {
    return [`Due ${when}.`, `Refreshes: ${refreshesText(now)}.`, now.isEnabled ? 'Switched on.' : 'Switched off.']
  }

  const was = before.schedule
  const said: string[] = []
  if (was.cron !== now.cron || was.timeZone !== now.timeZone) {
    said.push(`Due ${when}, where it was ${was.says ?? `${was.cron} (${was.timeZone})`}.`)
  }

  if (refreshesText(was) !== refreshesText(now)) {
    said.push(`Refreshes: ${refreshesText(now)}, where it was: ${refreshesText(was)}.`)
  }

  if (was.isEnabled !== now.isEnabled) {
    said.push(now.isEnabled ? 'Switched on.' : 'Switched off.')
  }

  if (was.description !== now.description) {
    said.push(now.description === null ? 'Its description was taken away.' : `Described as: ${now.description}`)
  }

  if (was.owner !== now.owner) {
    said.push(`${now.owner ?? 'Nobody'} took it over from ${was.owner ?? 'nobody'}.`)
  }

  return said
}
