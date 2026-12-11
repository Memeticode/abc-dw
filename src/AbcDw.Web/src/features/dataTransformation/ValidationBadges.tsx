import type {
  ValidationCheck,
  ValidationLevel,
  ValidationSeverity,
  ValidationStatus,
  ValidationSummary,
} from '../../api/validations'
import { levelText, summaryText } from './validationText'

// How validations stand, as badges: one validation by the check that holds for it, and the
// validations of a transformation taken together.

const classOfStatus: Record<ValidationStatus, string> = {
  Healthy: 'ok',
  Warnings: 'warn',
  Invalid: 'danger',
}

/**
 * What the validations of a transformation come to, as a badge: Healthy, Warnings, or Invalid.
 * When that cannot be said, because not every one has been checked, it says so. Nothing is
 * shown for a transformation without validations.
 */
export function ValidationStatusBadge({ summary, quiet = false }: { summary: ValidationSummary; quiet?: boolean }) {
  if (summary.total === 0) return null
  if (summary.status === null) {
    // Where there is little room, what is not known is not said.
    return quiet ? null : (
      <span className="badge" title={summaryText(summary)}>
        Not all checked
      </span>
    )
  }

  return (
    <span className={`badge ${classOfStatus[summary.status]}`} title={summaryText(summary)}>
      {summary.status}
    </span>
  )
}

/** What a row a validation returns stands for, as it is written beside its name. */
export function LevelBadge({ level }: { level: ValidationLevel }) {
  return (
    <span className="badge" title={levelText[level].title}>
      {levelText[level].label}
    </span>
  )
}

/** How much it matters when a validation fails, as it is written beside its name. */
export function SeverityBadge({ severity }: { severity: ValidationSeverity }) {
  return (
    <span
      className="badge"
      title={
        severity === 'Error'
          ? 'While it fails, the transformation is invalid.'
          : 'While it fails, the transformation has warnings.'
      }
    >
      {severity}
    </span>
  )
}

/**
 * How one validation stands by the check that holds for it: passed, failed, could not be
 * checked, or not checked. One that did not pass is red when it is an error and amber when
 * it is a warning, as it is set now.
 */
export function StandingBadge({ check, severity }: { check: ValidationCheck | null; severity: ValidationSeverity }) {
  if (check === null) {
    return (
      <span className="badge" title="It has not been checked since its SQL or the rows of the transformation last changed.">
        Not checked
      </span>
    )
  }

  if (check.outcome === 'Passed') return <span className="badge ok">Passed</span>
  const tone = severity === 'Error' ? 'danger' : 'warn'
  return check.outcome === 'Failed' ? (
    <span className={`badge ${tone}`}>Failed</span>
  ) : (
    <span className={`badge ${tone}`} title={check.reason ?? undefined}>
      Could not be checked
    </span>
  )
}
