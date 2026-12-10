import type { RefreshExecution } from '../../api/transformations'
import type { ValidationSummary } from '../../api/validations'

// How validations stand, and how long a check took, in words.

const plural = (count: number, one: string, many: string) => `${count.toLocaleString()} ${count === 1 ? one : many}`

/**
 * How the validations of a transformation stand, in words: how many there are, and how many
 * passed, did not pass, and have yet to be checked.
 */
export function summaryText(summary: ValidationSummary): string {
  if (summary.total === 0) return 'No validations'
  const parts = [
    summary.passed > 0 ? `${summary.passed.toLocaleString()} passed` : '',
    summary.errors > 0 ? `${plural(summary.errors, 'error', 'errors')} not passing` : '',
    summary.warnings > 0 ? `${plural(summary.warnings, 'warning', 'warnings')} not passing` : '',
    summary.notChecked > 0 ? `${summary.notChecked.toLocaleString()} not checked` : '',
  ].filter((part) => part !== '')
  return `${plural(summary.total, 'validation', 'validations')}: ${parts.join(', ')}`
}

/**
 * How the validations went when an execution had published its rows, as a summary. Null when
 * the execution does not say: it published nothing, or they were not all checked.
 */
export function summaryOfExecution(execution: RefreshExecution): ValidationSummary | null {
  if (execution.validations === null) return null
  const warnings = execution.validationWarnings ?? 0
  const errors = execution.validationErrors ?? 0
  return {
    status: execution.validationStatus,
    total: execution.validations,
    passed: execution.validations - warnings - errors,
    warnings,
    errors,
    notChecked: 0,
  }
}

/** How many rows fail, in words. */
export function failingText(rows: number): string {
  return rows === 0 ? 'No row fails' : `${plural(rows, 'row fails', 'rows fail')}`
}

/** How long a check took, in words. */
export function tookText(durationMs: number): string {
  if (durationMs < 1000) return `${Math.max(1, Math.round(durationMs))} ms`
  if (durationMs < 90_000) return `${(durationMs / 1000).toFixed(durationMs < 10_000 ? 1 : 0)} s`
  return `${Math.round(durationMs / 60_000)} min`
}
