import type { RefreshExecution } from '../../api/transformations'
import type { ValidationLevel, ValidationSummary } from '../../api/validations'

// How validations stand, what they return, and how long a check took, in words.

const plural = (count: number, one: string, many: string) => `${count.toLocaleString()} ${count === 1 ? one : many}`

/**
 * How a level is spoken of. What a validation of rows returns are rows of the table that
 * fail. What an aggregate one returns is what is wrong with the rows taken together, so it
 * is not called rows that fail.
 */
export const levelText: Record<
  ValidationLevel,
  {
    /** What the level is called where one is chosen or shown. */
    label: string
    /** What a validation of the level is, in a sentence. */
    title: string
    /** What it returns, as a heading. */
    returned: string
    /** What it returns, in the middle of a sentence. */
    returns: string
    /** How many rows a check counted, as the heading of a column. */
    counted: string
    /** SQL to start one from, for a table. */
    starter: (table: string) => string
    /** SQL that shows what one looks like, for a table. */
    example: (table: string) => string
    /** A name that shows what one is called. */
    exampleName: string
  }
> = {
  Row: {
    label: 'Rows',
    title: 'Each row it returns is a row of the table that fails.',
    returned: 'Rows that fail',
    returns: 'the rows that fail',
    counted: 'Rows that fail',
    starter: (table) => `SELECT *\nFROM ${table}\nWHERE `,
    example: (table) => `SELECT * FROM ${table} WHERE amount < 0`,
    exampleName: 'Every order has an amount',
  },
  Aggregate: {
    label: 'Aggregate',
    title: 'It aggregates the rows of the table, and what it returns is what is wrong with them taken together.',
    returned: 'What it returns',
    returns: 'what it returns',
    counted: 'Rows returned',
    starter: (table) => `SELECT COUNT(*) AS row_count\nFROM ${table}\nHAVING `,
    example: (table) => `SELECT COUNT(*) AS row_count FROM ${table} HAVING COUNT(*) = 0`,
    exampleName: 'The newest order is of today',
  },
}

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

/** How many rows a validation returns now, in words. */
export function returnedText(level: ValidationLevel, rows: number): string {
  if (level === 'Row') return rows === 0 ? 'No row fails' : plural(rows, 'row fails', 'rows fail')
  return rows === 0 ? 'It returns no rows' : `It returns ${plural(rows, 'row', 'rows')}`
}

/** How many rows a check of a validation counted, in words. */
export function countedText(level: ValidationLevel, rows: number): string {
  if (level === 'Row') return rows === 0 ? 'No row failed' : plural(rows, 'row failed', 'rows failed')
  return rows === 0 ? 'It returned no rows' : `It returned ${plural(rows, 'row', 'rows')}`
}

/** How long a check took, in words. */
export function tookText(durationMs: number): string {
  if (durationMs < 1000) return `${Math.max(1, Math.round(durationMs))} ms`
  if (durationMs < 90_000) return `${(durationMs / 1000).toFixed(durationMs < 10_000 ? 1 : 0)} s`
  return `${Math.round(durationMs / 60_000)} min`
}
