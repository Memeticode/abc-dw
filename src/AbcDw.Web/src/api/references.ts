import { api } from './client'

// The reference endpoints of the API, with the shapes they take and return.

export const dataKinds = [
  'String',
  'Int32',
  'Int64',
  'Decimal',
  'Boolean',
  'Date',
  'DateTime',
  'DateTimeOffset',
  'Time',
  'Int16',
  'Float32',
  'Float64',
  'Uuid',
  'Binary',
  'JSON',
] as const

/** The kind of value a column holds. */
export type DataKind = (typeof dataKinds)[number]

export interface Column {
  name: string
  dataKind: DataKind
  isNullable: boolean
  /** True for an identity column, which the database fills in with a number of its own for each new row. */
  isIdentity: boolean
  /**
   * The number the first row gets in an identity column, as a string of digits, because it
   * can be larger than a number in a browser can hold exactly. Null for any other column.
   */
  identitySeed: string | null
  /** How much further on each row's number is than that of the row before it, as a string of digits. */
  identityIncrement: string | null
  /** The most characters a String column holds, or null for text of any length. */
  maxLength: number | null
  /** How many digits a Decimal column holds in all. Null for a column that is not a decimal one. */
  precision: number | null
  /** How many of a Decimal column's digits are after the decimal point. */
  scale: number | null
}

/**
 * A column as it is asked for when a reference is created, or a column is added or changed.
 * A size that is left out or null is left to the server: text of any length, and 38 digits
 * with 10 of them after the decimal point. An identity column that says nothing more starts
 * at 1 and goes up by 1.
 */
export interface NewColumn {
  name: string
  dataKind: DataKind
  isNullable: boolean
  isIdentity?: boolean
  identitySeed?: string | null
  identityIncrement?: string | null
  maxLength?: number | null
  precision?: number | null
  scale?: number | null
}

export interface Reference {
  id: string
  columns: Column[]
  keyColumns: string[]
}

export interface ReferenceSummary {
  id: string
}

/**
 * A value of a row as the API writes it. Whole numbers too large for a browser, decimals,
 * dates, and times all arrive as strings; see SqlValueJson in the server for the full list.
 */
export type Value = string | number | boolean | null

/** The values of one row by column name. */
export type RowValues = Record<string, Value>

export interface RowSet {
  columns: Column[]
  rows: Value[][]
  totalRowCount: number
}

export interface PreviewStep {
  description: string
  statements: string[]
}

/** What a change to a reference would do, worked out without making it. */
export interface Preview {
  wouldSucceed: boolean
  steps: PreviewStep[]
  failureReason: string | null
  /** What the change would cost beyond what was asked for, such as values in the history that would be cleared. */
  warnings: string[]
}

export type FilterOperator =
  | 'Equal'
  | 'NotEqual'
  | 'LessThan'
  | 'LessThanOrEqual'
  | 'GreaterThan'
  | 'GreaterThanOrEqual'
  | 'Contains'
  | 'StartsWith'
  | 'IsNull'
  | 'IsNotNull'

export interface Filter {
  column: string
  operator: FilterOperator
  /** The value to compare with, as text. Not used by IsNull and IsNotNull. */
  value: string
}

export interface Sort {
  column: string
  descending: boolean
}

export interface RowsRequest {
  limit: number
  offset: number
  sort: Sort | null
  filters: Filter[]
}

/** A change to one column: the column as it is to be, found by the name it has now. */
export interface ColumnAlteration {
  column: string
  to: NewColumn
}

export interface ColumnChange {
  add: NewColumn[]
  drop: string[]
  change?: ColumnAlteration[]
  /**
   * True to make a change that the rows of the reference allow but its history does not. The
   * values in the history that no longer fit are then cleared. Sent only once the user has
   * been shown what would be lost.
   */
  loseHistory?: boolean
}

export interface User {
  name: string
  isSignedIn: boolean
}

/** Whether a filter operator compares with a value. */
export function takesValue(operator: FilterOperator): boolean {
  return operator !== 'IsNull' && operator !== 'IsNotNull'
}

/** The columns of a reference by name, in order, as one text. */
export const shapeOf = (reference: Reference) => reference.columns.map((column) => column.name).join(',')

/**
 * The keys under which answers are cached. Everything about one reference is under
 * ['references', id], so a change to it makes all of that stale in one go.
 *
 * The rows and the history of a reference are shaped by its columns, so they are kept under
 * the names of those columns as well. Once a column is added, dropped, or renamed, what was
 * read before is never shown against the new columns while the new answer is on its way.
 */
export const queryKeys = {
  me: ['me'] as const,
  references: ['references'] as const,
  reference: (id: string) => ['references', id] as const,
  definition: (id: string) => ['references', id, 'definition'] as const,
  rows: (reference: Reference, request: RowsRequest) =>
    ['references', reference.id, 'rows', shapeOf(reference), request] as const,
  history: (reference: Reference, key: RowValues) =>
    ['references', reference.id, 'history', shapeOf(reference), key] as const,
  changes: (reference: Reference, limit: number, offset: number) =>
    ['references', reference.id, 'changes', shapeOf(reference), limit, offset] as const,
}

const pathOf = (id: string) => `/references/${encodeURIComponent(id)}`

const withComment = (comment: string) => (comment.trim() === '' ? undefined : comment)

export const getMe = () => api.get<User>('/me')

export const listReferences = () => api.get<ReferenceSummary[]>('/references')

export const getReference = (id: string) => api.get<Reference>(pathOf(id))

export const createReference = (reference: { id: string; columns: NewColumn[]; keyColumns: string[] }) =>
  api.post<Reference>('/references', reference)

export const previewDropReference = (id: string) => api.delete<Preview>(`${pathOf(id)}?preview=true`)

export const dropReference = (id: string) => api.delete<void>(pathOf(id))

export const previewColumnChange = (id: string, change: ColumnChange) =>
  api.post<Preview>(`${pathOf(id)}/columns?preview=true`, change)

export const changeColumns = (id: string, change: ColumnChange) =>
  api.post<Reference>(`${pathOf(id)}/columns`, change)

export function getRows(id: string, request: RowsRequest) {
  const query = new URLSearchParams({ limit: String(request.limit), offset: String(request.offset) })
  if (request.sort) {
    query.set('sort', `${request.sort.descending ? '-' : ''}${request.sort.column}`)
  }

  for (const filter of request.filters) {
    query.append(
      'filter',
      takesValue(filter.operator)
        ? `${filter.column}:${filter.operator}:${filter.value}`
        : `${filter.column}:${filter.operator}`,
    )
  }

  return api.get<RowSet>(`${pathOf(id)}/rows?${query}`)
}

export const addRow = (id: string, row: RowValues, comment: string) =>
  api.post<{ rows: number }>(`${pathOf(id)}/rows`, { rows: [row], comment: withComment(comment) })

export const changeRow = (id: string, key: RowValues, values: RowValues, comment: string) =>
  api.patch<{ rows: number }>(`${pathOf(id)}/rows`, { key, values, comment: withComment(comment) })

export const removeRow = (id: string, key: RowValues, comment: string) =>
  api.post<{ rows: number }>(`${pathOf(id)}/rows/delete`, { key, comment: withComment(comment) })

/** Reads the changes made to one row, newest first. */
export function getRowHistory(id: string, key: RowValues, limit: number) {
  const query = new URLSearchParams({ limit: String(limit) })
  for (const [column, value] of Object.entries(key)) {
    query.append('key', `${column}:${String(value)}`)
  }

  return api.get<RowSet>(`${pathOf(id)}/rows/history?${query}`)
}

/** Reads the changes made to any row of a reference, newest first. */
export const getChanges = (id: string, limit: number, offset: number) =>
  api.get<RowSet>(`${pathOf(id)}/changes?limit=${limit}&offset=${offset}`)
