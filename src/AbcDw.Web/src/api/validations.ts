import { api } from './client'
import type { RelationName, RowsPageRequest } from './dataSources'
import type { Preview } from './preview'
import { rowsQuery, type RowSet } from './references'
import type { Page, TransformationColumn, TransformationRead } from './transformations'

// The validation endpoints of the API, with the shapes they take and return.

/**
 * What a row that a validation returns stands for: a row of the table that fails, or, for an
 * aggregate validation, what is wrong with the rows of the table taken together.
 */
export type ValidationLevel = 'Row' | 'Aggregate'

/** How much it matters when a validation fails. */
export type ValidationSeverity = 'Error' | 'Warning'

/** What a check found: nothing fails, rows fail, or the rows could not be counted. */
export type ValidationOutcome = 'Passed' | 'Failed' | 'Broken'

/** What the validations of a transformation come to, taken together. */
export type ValidationStatus = 'Healthy' | 'Warnings' | 'Invalid'

/** How the validations of a transformation stand, in numbers, and what that comes to. */
export interface ValidationSummary {
  /** Null when there is nothing to say: there are no validations, or none is known to fail and not every one has been checked. */
  status: ValidationStatus | null
  total: number
  passed: number
  /** How many warnings did not pass: they failed, or could not be checked. */
  warnings: number
  /** How many errors did not pass. */
  errors: number
  /** How many have yet to be checked since they or the rows they look at last changed. */
  notChecked: number
}

/** One check of a validation: when it was made, and what it found. */
export interface ValidationCheck {
  id: string
  /** The revision of the validation's SQL that was checked. */
  revision: number
  /** How much it mattered that the validation failed, as it was set then. */
  severity: ValidationSeverity
  outcome: ValidationOutcome
  /** How many rows the validation returned, which is how many failed. Null when they could not be counted. */
  failingRows: number | null
  /** Why they could not be counted. */
  reason: string | null
  checkedAt: string
  checkedBy: string | null
  /** The execution of a refresh run it followed. Null for a check that was asked for by itself. */
  executionId: string | null
  durationMs: number
}

/** A validation as it is listed: what it is called and how it stands, without its SQL. */
export interface ValidationListItem {
  number: number
  name: string
  description: string | null
  level: ValidationLevel
  severity: ValidationSeverity
  revision: number
  changedAt: string
  removedAt: string | null
  /** The check that holds now. Null when the validation has yet to be checked. */
  check: ValidationCheck | null
}

/** The validations of a transformation, in the order of their numbers, with how they stand taken together. */
export interface ValidationList {
  summary: ValidationSummary
  items: ValidationListItem[]
}

/** A validation: its definition, what its view returns and reads now, how it stands, and what no longer agrees with the database. */
export interface Validation extends ValidationListItem {
  transformationId: string
  sql: string
  /** The view the validation is in the database. */
  view: RelationName
  createdAt: string
  createdBy: string | null
  changedBy: string | null
  removedBy: string | null
  /** The columns of each row the view returns. Empty when the view is not there. */
  columns: TransformationColumn[]
  /** What the view reads. Empty when the view is not there. */
  reads: TransformationRead[]
  problems: string[]
}

/**
 * What an entry in the record of a validation's changes says was done. Existing says that
 * nothing was: the validation was there before changes were kept, and the entry is what it
 * was then.
 */
export type ValidationChangeKind = 'Existing' | 'Added' | 'Changed' | 'Removed'

/**
 * One entry in the record of what was done to a validation, with the validation as it was
 * from then on. What a change did is told by setting its entry against the one before it.
 */
export interface ValidationChange {
  /** Which entry of the validation it is: 1 for its first. */
  sequence: number
  kind: ValidationChangeKind
  name: string
  description: string | null
  severity: ValidationSeverity
  sql: string
  /** The revision its SQL was at from then on: higher than in the entry before when the SQL was changed. */
  revision: number
  changedAt: string
  changedBy: string | null
  /** Why, when whoever did it said so. */
  comment: string | null
}

/** A validation to add, or what one that is there is to become. */
export interface ValidationDraft {
  name: string
  description: string | null
  /** The level of one that is there cannot be changed, so a change sends the level it has. */
  level: ValidationLevel
  severity: ValidationSeverity
  sql: string
}

/** What the database says SQL that is to be a validation returns and reads. */
export interface ValidationInspection {
  columns: TransformationColumn[]
  reads: TransformationRead[]
}

const path = (id: string) => `/transformations/${encodeURIComponent(id)}/validations`

/** The validations of a transformation, and with `removed` the ones that were removed as well. */
export const listValidations = (id: string, removed = false) =>
  api.get<ValidationList>(removed ? `${path(id)}?removed=true` : path(id))
export const getValidation = (id: string, number: number) => api.get<Validation>(`${path(id)}/${number}`)

/** What SQL returns and reads, and whether it can be a validation of the transformation at a level. Nothing is saved. */
export const inspectValidationSql = (id: string, level: ValidationLevel, sql: string) =>
  api.post<ValidationInspection>(`${path(id)}/inspect`, { sql, level })

/** The first rows the SQL returns, which are what fails now, and how many there are in all. */
export const previewValidationRows = (id: string, level: ValidationLevel, sql: string, limit: number) =>
  api.post<RowSet>(`${path(id)}/inspect/rows?limit=${limit}`, { sql, level })

/** Why a change is made, as a request sends it: left out when nothing was said. */
const why = (text: string) => (text.trim() === '' ? undefined : text)

export const addValidation = (id: string, draft: ValidationDraft, reason = '') =>
  api.post<Validation>(path(id), { ...draft, comment: why(reason) })
export const previewAddValidation = (id: string, draft: ValidationDraft) =>
  api.post<Preview>(`${path(id)}?preview=true`, draft)
export const changeValidation = (id: string, number: number, draft: ValidationDraft, reason = '') =>
  api.put<Validation>(`${path(id)}/${number}`, { ...draft, comment: why(reason) })
export const previewChangeValidation = (id: string, number: number, draft: ValidationDraft) =>
  api.put<Preview>(`${path(id)}/${number}?preview=true`, draft)
export const removeValidation = (id: string, number: number, reason = '') =>
  api.delete<void>(`${path(id)}/${number}${why(reason) === undefined ? '' : `?comment=${encodeURIComponent(reason)}`}`)
export const previewRemoveValidation = (id: string, number: number) =>
  api.delete<Preview>(`${path(id)}/${number}?preview=true`)

/** Checks one validation now. The answer comes when its rows have been counted. */
export const checkValidation = (id: string, number: number) => api.post<ValidationCheck>(`${path(id)}/${number}/check`)

/** Checks every validation of a transformation now, and answers with the list as it stands then. */
export const checkAllValidations = (id: string) => api.post<ValidationList>(`${path(id)}/check`)

/** A page of the rows a validation returns now, which are what fails it. */
export const getValidationRows = (id: string, number: number, request: RowsPageRequest) =>
  api.get<RowSet>(`${path(id)}/${number}/rows?${rowsQuery(request)}`)

/** A page of the checks that were made of a validation, the newest first. */
export const listValidationChecks = (id: string, number: number, limit: number, offset: number) =>
  api.get<Page<ValidationCheck>>(`${path(id)}/${number}/checks?limit=${limit}&offset=${offset}`)

/** What was done to a validation, the latest first: that it was added, each change, and that it was removed. */
export const listValidationChanges = (id: string, number: number) =>
  api.get<ValidationChange[]>(`${path(id)}/${number}/changes`)

/** How many validations did not pass, of either severity. */
export const failing = (summary: ValidationSummary) => summary.warnings + summary.errors

/**
 * The keys under which answers are cached. They are under the key of the transformation, so
 * whatever makes what is known of a transformation stale makes its validations stale too.
 */
export const validationKeys = {
  list: (id: string) => ['transformations', id, 'validations', 'list'] as const,
  /** Every validation a transformation has or had, as its history lists them. */
  history: (id: string) => ['transformations', id, 'validations', 'history'] as const,
  one: (id: string, number: number) => ['transformations', id, 'validations', number] as const,
  rows: (id: string, number: number, request: RowsPageRequest) =>
    ['transformations', id, 'validations', number, 'rows', request] as const,
  checks: (id: string, number: number, limit: number, offset: number) =>
    ['transformations', id, 'validations', number, 'checks', limit, offset] as const,
  changes: (id: string, number: number) => ['transformations', id, 'validations', number, 'changes'] as const,
}
