import { api } from './client'
import type { Preview } from './preview'
import type { RefreshType } from './transformations'

// The endpoints for the schedules of refreshes, with the shapes they return. When a schedule
// is due is said three ways: as its cron expression, in words, and as moments. The words and
// the moments are the server's, which is the one place a cron expression is read.

/** What came of a moment at which a schedule was due. */
export type RefreshScheduleOutcome = 'Waiting' | 'Started' | 'StartedLate' | 'Skipped' | 'NotStarted'

/** What came of one moment at which a schedule was due. */
export interface RefreshScheduleMoment {
  dueAt: string
  outcome: RefreshScheduleOutcome
  /** The refresh run that was started for it, when one was. */
  runId: string | null
  /** Why no run was started, or why one was started late. */
  note: string | null
  recordedAt: string
}

/** A schedule of refreshes: what it refreshes, when it is due, and who owns it. */
export interface RefreshSchedule {
  id: string
  description: string | null
  /** When it is due, as a cron expression of five fields. */
  cron: string
  /** The time zone whose time of day and days the expression names, as the tz database calls it, or UTC. */
  timeZone: string
  /** When it is due, in words, with its time zone. Null when the server cannot read it. */
  says: string | null
  /** Why the server cannot read when it is due, or null when it can. */
  problem: string | null
  /** Whether it refreshes every transformation. */
  all: boolean
  /** The transformations it refreshes, when not all of them. */
  transformationIds: string[]
  withUpstream: boolean
  withDownstream: boolean
  /** Whether it is switched on. One that is switched off is never due. */
  isEnabled: boolean
  /** Who saved it last, as whom the runs it starts are started. */
  owner: string | null
  /** When it is next due. Null for one that is switched off. */
  nextDueAt: string | null
  /** What came of the latest moment it was due, or null when none has come. */
  latestMoment: RefreshScheduleMoment | null
  /** How the runs it starts refresh: incrementally, or by a reload. */
  type: RefreshType
}

/** The schedules there are, and whether the host starts the runs they say are due. */
export interface RefreshScheduleList {
  hostStartsSchedules: boolean
  schedules: RefreshSchedule[]
}

/** One entry in the record of what was done to a schedule, with the schedule as it was from then on. */
export interface RefreshScheduleChange {
  sequence: number
  kind: 'Created' | 'Changed'
  changedAt: string
  changedBy: string | null
  comment: string | null
  schedule: RefreshSchedule
}

/** One schedule with the moments it is next due at, what came of the latest ones, and what was done to it. */
export interface RefreshScheduleDetail {
  schedule: RefreshSchedule
  nextDueAt: string[]
  moments: RefreshScheduleMoment[]
  changes: RefreshScheduleChange[]
}

/** A cron expression in the time of a time zone, said in words and as the next moments it is due at. */
export interface RefreshScheduleTimes {
  cron: string
  timeZone: string
  says: string
  nextDueAt: string[]
}

/** A schedule as the form holds it, which creating one and changing one both send whole. */
export interface RefreshScheduleDraft {
  id: string
  description: string | null
  cron: string
  timeZone: string
  all: boolean
  transformationIds: string[]
  withUpstream: boolean
  withDownstream: boolean
  isEnabled: boolean
  type: RefreshType
}

export const refreshScheduleKeys = {
  all: ['refresh-schedules'] as const,
  one: (id: string) => ['refresh-schedules', id] as const,
  times: (cron: string, timeZone: string) => ['refresh-schedule-times', cron, timeZone] as const,
}

const path = (id: string) => `/refresh-schedules/${encodeURIComponent(id)}`

export const listRefreshSchedules = () => api.get<RefreshScheduleList>('/refresh-schedules')
export const getRefreshSchedule = (id: string) => api.get<RefreshScheduleDetail>(path(id))

/** Says an expression in words and as the next moments it is due at. What is no expression is refused with what is wrong. */
export const getRefreshScheduleTimes = (cron: string, timeZone: string) =>
  api.get<RefreshScheduleTimes>(
    `/refresh-schedule-times?cron=${encodeURIComponent(cron)}&timeZone=${encodeURIComponent(timeZone)}`,
  )

export const previewCreateRefreshSchedule = (draft: RefreshScheduleDraft) =>
  api.post<Preview>('/refresh-schedules?preview=true', draft)

/** Creates a schedule, which whoever creates it owns. */
export const createRefreshSchedule = (draft: RefreshScheduleDraft, comment: string) =>
  api.post<RefreshSchedule>('/refresh-schedules', { ...draft, comment: comment.trim() === '' ? null : comment })

export const previewChangeRefreshSchedule = (draft: RefreshScheduleDraft) =>
  api.put<Preview>(`${path(draft.id)}?preview=true`, draft)

/** Changes a schedule: it becomes what is given, whole, and whoever changes it owns it from then on. */
export const changeRefreshSchedule = (draft: RefreshScheduleDraft, comment: string) =>
  api.put<RefreshSchedule>(path(draft.id), { ...draft, comment: comment.trim() === '' ? null : comment })

export const previewRemoveRefreshSchedule = (id: string) => api.delete<Preview>(`${path(id)}?preview=true`)

/** Removes a schedule, with what was done to it and what came of its moments. The runs it started stay. */
export const removeRefreshSchedule = (id: string) => api.delete<void>(path(id))
