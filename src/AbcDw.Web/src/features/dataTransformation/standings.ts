import type { RefreshStatus, TransformationSummary } from '../../api/transformations'
import type { ValidationStatus } from '../../api/validations'

// How a transformation stands, in the two ways the list of them filters by: how its last
// refresh went, and what its validations come to. Each way has a word, and the way a refresh
// went also has a tone, which the dot before the transformation's ID is drawn in.

/**
 * How the last refresh of a transformation went, Never for one that has not been refreshed, or
 * Cleared for one whose table a change cleared since.
 */
export type RefreshStanding = RefreshStatus | 'Cleared' | 'Never'

/**
 * What the validations of a transformation come to: Healthy, Warnings, or Invalid, or
 * NotAllChecked while none is known to fail and some have yet to be checked, or None for a
 * transformation without validations.
 */
export type ValidationStanding = ValidationStatus | 'NotAllChecked' | 'None'

/**
 * The tone of a dot: the colour that the badge of the same word has elsewhere. Unknown is a
 * ring with nothing in it, for what has yet to be found out.
 */
export type DotTone = 'ok' | 'warn' | 'danger' | 'running' | 'pending' | 'unknown'

/** The ways a refresh can stand, in the order a choice of them is offered. */
export const refreshStandings: RefreshStanding[] = [
  'Succeeded',
  'Failed',
  'Interrupted',
  'Cancelled',
  'Skipped',
  'Running',
  'Pending',
  'Cleared',
  'Never',
]

/** The ways validations can stand, in the order a choice of them is offered. */
export const validationStandings: ValidationStanding[] = ['Healthy', 'Warnings', 'Invalid', 'NotAllChecked', 'None']

export const refreshStandingOf = (transformation: TransformationSummary): RefreshStanding =>
  transformation.cleared !== null ? 'Cleared' : (transformation.latestExecution?.status ?? 'Never')

export const validationStandingOf = (transformation: TransformationSummary): ValidationStanding =>
  transformation.validations.total === 0 ? 'None' : (transformation.validations.status ?? 'NotAllChecked')

/** The word for a way a refresh can stand. */
export const refreshText = (standing: RefreshStanding): string => (standing === 'Never' ? 'Never refreshed' : standing)

/** The word for a way validations can stand. */
export const validationText = (standing: ValidationStanding): string =>
  standing === 'NotAllChecked' ? 'Not all checked' : standing === 'None' ? 'No validations' : standing

export const refreshTone: Record<RefreshStanding, DotTone> = {
  Succeeded: 'ok',
  Failed: 'danger',
  Interrupted: 'danger',
  Cancelled: 'warn',
  Skipped: 'warn',
  Running: 'running',
  Pending: 'pending',
  Cleared: 'unknown',
  Never: 'unknown',
}

/** What the dot of a transformation's last refresh says when it is pointed at. */
export function refreshDotLabel(transformation: TransformationSummary): string {
  const standing = refreshStandingOf(transformation)
  return standing === 'Never'
    ? 'Never refreshed'
    : standing === 'Cleared'
      ? 'Cleared by a change, not refreshed since'
      : `Last refresh: ${standing}`
}
