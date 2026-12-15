import { api, ApiError } from './client'
import type { DataKind } from './dataKinds'
import type { Preview } from './preview'

// The reference endpoints of the API, with the shapes they take and return.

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
  /** What the column holds, in the words of whoever made it, kept in the database with the column. Null when nothing was said. */
  comment: string | null
}

/** The longest comment a column can have. */
export const maxColumnCommentLength = 2000

/** The longest description a reference can have. */
export const maxDescriptionLength = 2000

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
  /** What the column holds. Empty or left out, it has no comment: in a change, that takes away the one it has. */
  comment?: string | null
}

/** One of the columns an index is ordered by. */
export interface IndexColumn {
  name: string
  /** Whether the index runs from the largest value to the smallest in this column. */
  isDescending: boolean
}

/** An index of a reference's table, beyond the one that keeps its key. */
export interface ReferenceIndex {
  /**
   * The name the index has in the database, which AbcDw gave it. It says nothing of the
   * index and is shown nowhere: it is what the index is dropped by.
   */
  name: string
  /** What the index is ordered by, most significant first. */
  columns: IndexColumn[]
  /** Whether no two rows may hold the same values in those columns. Null counts as a value. */
  isUnique: boolean
  /** The columns kept in the index without being part of its order. One that was added here has none. */
  includedColumns: string[]
}

/** An index a reference is to be given. AbcDw names it. */
export interface NewIndex {
  columns: IndexColumn[]
  isUnique: boolean
}

/** A foreign key of a reference's table: columns of its own that refer to the rows of another table. */
export interface ReferenceForeignKey {
  /**
   * The name the foreign key has in the database, which AbcDw gave it. It says nothing of
   * the foreign key and is shown nowhere: it is what the foreign key is dropped by.
   */
  name: string
  /** The columns of the reference that refer to the other table. */
  columns: string[]
  /**
   * The ID of the reference referred to. Null for a foreign key that was made by other
   * means and refers to a table that is not a reference's.
   */
  referencedReference: string | null
  /** The table referred to, as its schema and its name with a dot between them. */
  referencedTable: string
  /** The column of the other table that each of the columns refers to, in the same order. */
  referencedColumns: string[]
  /** Whether removing a row that is referred to removes the rows that refer to it. One that was added here does not. */
  cascadesDeletes: boolean
}

/** A foreign key a reference is to be given: its columns, and the key columns of another reference they refer to. AbcDw names it. */
export interface NewForeignKey {
  columns: string[]
  referencedReference: string
  referencedColumns: string[]
}

/** What a check asks of a column. */
export type CheckKind = 'Compare' | 'Between' | 'OneOf' | 'NotBlank' | 'MinLength' | 'Like' | 'CompareColumns'

/** How a column compares to a value, or to another column, in a check. */
export type Comparison = 'Equal' | 'NotEqual' | 'LessThan' | 'LessThanOrEqual' | 'GreaterThan' | 'GreaterThanOrEqual'

/**
 * What a check asks of the rows of a reference. Values are written as a cell of an import is:
 * one for `Compare`, the smallest and the largest for `Between`, one or more for `OneOf`, and
 * the pattern for `Like`, in which `%` stands for any text and `_` for any one character.
 */
export interface CheckCondition {
  kind: CheckKind
  column: string
  comparison?: Comparison | null
  values?: string[] | null
  length?: number | null
  otherColumn?: string | null
}

/** A check of a reference's table: a condition every row meets, or holds no value in a column it reads. */
export interface ReferenceCheck {
  /**
   * The name the check has in the database, which AbcDw gave it. It says nothing of the
   * check and is shown nowhere: it is what the check is dropped by.
   */
  name: string
  /** The columns the check reads, in table order. */
  columns: string[]
  /** The check in the database's own SQL. */
  definition: string
  /** What the check asks, in words, or its SQL for one that was made by other means. */
  description: string
  /** The condition it was given here, or null for one that was made by other means. */
  condition: CheckCondition | null
}

export interface Reference {
  id: string
  columns: Column[]
  keyColumns: string[]
  /** The indexes of its table beyond the one that keeps its key, in the order they were given to it. */
  indexes: ReferenceIndex[]
  /** The foreign keys of its table, in the order they were given to it. */
  foreignKeys: ReferenceForeignKey[]
  /** The checks of its table, in the order they were given to it. */
  checks: ReferenceCheck[]
  /** What it holds and what it is for, in plain text, kept as the comment of its table. Null when it has not been described. */
  description: string | null
}

export interface ReferenceSummary {
  id: string
  /** What it holds and what it is for. Null when it has not been described. */
  description: string | null
}

/**
 * What an entry in the history of a reference's definition says was done. `Existing` stands
 * for a reference that was there before its definition was kept.
 */
export type DefinitionChangeKind =
  | 'Existing'
  | 'Created'
  | 'ColumnsChanged'
  | 'IndexAdded'
  | 'IndexDropped'
  | 'ForeignKeyAdded'
  | 'ForeignKeyDropped'
  | 'CheckAdded'
  | 'CheckDropped'
  | 'DescriptionChanged'

/** A column of a reference as an entry of its definition's history has it. */
export interface DefinitionColumn {
  /** The column. An identity column's seed and increment are not kept. */
  column: Column
  /** The name it had in the entry before, which differs when it was renamed. Null in the first entry, and for a column the entry added. */
  previousName: string | null
  /** Its place in the key, from 0, or null when it is not a key column. */
  keyPosition: number | null
}

/** One entry in the history of a reference's definition, with the columns and the description it had from then on. */
export interface DefinitionChange {
  sequence: number
  kind: DefinitionChangeKind
  /** Which index, foreign key, or check was added or dropped, in words, told by what it is. Null for the other kinds. */
  detail: string | null
  columns: DefinitionColumn[]
  /** What the reference was described as from then on. Null when it had no description. */
  description: string | null
  /** When it was done. Null for `Existing`, which was not done at a known time. */
  changedAt: string | null
  changedBy: string | null
  /** Why, when whoever did it said so. */
  comment: string | null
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
  /** Why the change is made, kept in the history of the definition. */
  comment?: string
}

export interface User {
  name: string
  isSignedIn: boolean
}

/**
 * What an import does about the rows a reference already holds: add every row given and
 * refuse one whose key is there, change the rows whose key is there where their values differ,
 * or do that and remove the rows that are not given.
 */
export type ImportMode = 'Add' | 'AddOrChange' | 'Replace'

/** How the text of a file is to be read. What is left out is left to the server. */
export interface CsvOptions {
  /** The one character between the cells of a row. Left out, the server finds it from the first line. */
  delimiter?: string
  /** The one character a cell is put in to hold what it otherwise could not, or nothing when the text uses none. */
  quote?: string
  /** Whether the first line names the columns. Left out, it does. */
  hasHeader?: boolean
}

/**
 * The rows of an import: the text of a file with how it is to be read, or rows of cells that
 * were typed. A cell is text as a value is written, or null for no value. The columns are
 * named with rows of cells, and with the text of a file only when its first line does not name them.
 */
export type ImportRows =
  | { csv: { text: string } & CsvOptions; columns?: string[] }
  | { columns: string[]; rows: (string | null)[][] }

export type ImportRequest = { mode: ImportMode; comment?: string } & ImportRows

/** Something that keeps an import from being made. */
export interface ImportProblem {
  /** The line of the text the row was read from, or the row's place among the rows given, from 1. Null when it is about no one row. */
  line: number | null
  column: string | null
  message: string
}

/** What an import did, or, for a check, what it would do. */
export interface ImportResult {
  /** True when the rows were brought in. Always false for a check. */
  imported: boolean
  /** How many rows were given. */
  rows: number
  added: number
  changed: number
  /** How many rows the reference holds as they were given. They are left alone, and nothing is recorded for them. */
  unchanged: number
  /** How many rows of the reference were not given and are removed. Always 0 unless everything is replaced. */
  removed: number
  /** What keeps the import from being made. Empty when it can be made. The four counts are 0 when it cannot. */
  problems: ImportProblem[]
  /** True when the list of problems is full, so that there may be more. */
  hasMoreProblems: boolean
  /** The columns the cells were read for, as they were named. */
  columns: string[]
  /** The delimiter the text of a file was read with, or null when rows of cells were given. */
  delimiter: string | null
  /** The first rows as they were read from the text of a file. Empty when rows of cells were given. */
  sample: (string | null)[][]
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
  definitionChanges: (id: string) => ['references', id, 'definition-changes'] as const,
}

const pathOf = (id: string) => `/references/${encodeURIComponent(id)}`

const withComment = (comment: string) => (comment.trim() === '' ? undefined : comment)

/** The query that says why, for a change sent without a body, or nothing when nothing was said. */
const whyQuery = (why: string) => (why.trim() === '' ? '' : `?comment=${encodeURIComponent(why)}`)

export const getMe = () => api.get<User>('/me')

export const listReferences = () => api.get<ReferenceSummary[]>('/references')

export const getReference = (id: string) => api.get<Reference>(pathOf(id))

/**
 * A reference as it is asked for: its ID, its description, its columns, and its key, and
 * the foreign keys, checks, and indexes it is to have from the start, which are created with
 * it or not at all.
 */
export interface NewReference {
  id: string
  description: string | null
  columns: NewColumn[]
  keyColumns: string[]
  foreignKeys?: NewForeignKey[]
  /** Each check by its condition, as a check of a reference is read. */
  checks?: { condition: CheckCondition }[]
  indexes?: NewIndex[]
}

export const createReference = (reference: NewReference, why = '') =>
  api.post<Reference>('/references', { ...reference, comment: withComment(why) })

export const previewSetDescription = (id: string, description: string | null) =>
  api.put<Preview>(`${pathOf(id)}/description?preview=true`, { description })

/** Gives the reference another description, or none, and answers with the reference as it is afterwards. */
export const setDescription = (id: string, description: string | null, why = '') =>
  api.put<Reference>(`${pathOf(id)}/description`, { description, comment: withComment(why) })

export const previewDropReference = (id: string) => api.delete<Preview>(`${pathOf(id)}?preview=true`)

export const dropReference = (id: string) => api.delete<void>(pathOf(id))

export const previewColumnChange = (id: string, change: ColumnChange) =>
  api.post<Preview>(`${pathOf(id)}/columns?preview=true`, change)

export const changeColumns = (id: string, change: ColumnChange, why = '') =>
  api.post<Reference>(`${pathOf(id)}/columns`, { ...change, comment: withComment(why) })

const indexPathOf = (id: string, index: ReferenceIndex) => `${pathOf(id)}/indexes/${encodeURIComponent(index.name)}`

export const previewAddIndex = (id: string, index: NewIndex) =>
  api.post<Preview>(`${pathOf(id)}/indexes?preview=true`, index)

/** Gives the reference an index, and answers with the reference as it is afterwards. */
export const addIndex = (id: string, index: NewIndex, why = '') =>
  api.post<Reference>(`${pathOf(id)}/indexes`, { ...index, comment: withComment(why) })

export const previewDropIndex = (id: string, index: ReferenceIndex) =>
  api.delete<Preview>(`${indexPathOf(id, index)}?preview=true`)

/** Takes an index away from the reference, and answers with the reference as it is afterwards. */
export const dropIndex = (id: string, index: ReferenceIndex, why = '') =>
  api.delete<Reference>(`${indexPathOf(id, index)}${whyQuery(why)}`)

const foreignKeyPathOf = (id: string, foreignKey: ReferenceForeignKey) =>
  `${pathOf(id)}/foreign-keys/${encodeURIComponent(foreignKey.name)}`

export const previewAddForeignKey = (id: string, foreignKey: NewForeignKey) =>
  api.post<Preview>(`${pathOf(id)}/foreign-keys?preview=true`, foreignKey)

/** Gives the reference a foreign key, and answers with the reference as it is afterwards. */
export const addForeignKey = (id: string, foreignKey: NewForeignKey, why = '') =>
  api.post<Reference>(`${pathOf(id)}/foreign-keys`, { ...foreignKey, comment: withComment(why) })

export const previewDropForeignKey = (id: string, foreignKey: ReferenceForeignKey) =>
  api.delete<Preview>(`${foreignKeyPathOf(id, foreignKey)}?preview=true`)

/** Takes a foreign key away from the reference, and answers with the reference as it is afterwards. */
export const dropForeignKey = (id: string, foreignKey: ReferenceForeignKey, why = '') =>
  api.delete<Reference>(`${foreignKeyPathOf(id, foreignKey)}${whyQuery(why)}`)

const checkPathOf = (id: string, check: ReferenceCheck) => `${pathOf(id)}/checks/${encodeURIComponent(check.name)}`

export const previewAddCheck = (id: string, condition: CheckCondition) =>
  api.post<Preview>(`${pathOf(id)}/checks?preview=true`, { condition })

/** Gives the reference a check, and answers with the reference as it is afterwards. */
export const addCheck = (id: string, condition: CheckCondition, why = '') =>
  api.post<Reference>(`${pathOf(id)}/checks`, { condition, comment: withComment(why) })

export const previewDropCheck = (id: string, check: ReferenceCheck) =>
  api.delete<Preview>(`${checkPathOf(id, check)}?preview=true`)

/** Takes a check away from the reference, and answers with the reference as it is afterwards. */
export const dropCheck = (id: string, check: ReferenceCheck, why = '') =>
  api.delete<Reference>(`${checkPathOf(id, check)}${whyQuery(why)}`)

/**
 * A request for a page of rows as the query of an address: `limit`, `offset`, `sort`, and a
 * `filter` for each condition. It is the same for the rows of a reference, a dataset, and a
 * transformation.
 */
export function rowsQuery(request: RowsRequest) {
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

  return query
}

export const getRows = (id: string, request: RowsRequest) =>
  api.get<RowSet>(`${pathOf(id)}/rows?${rowsQuery(request)}`)

export const addRow = (id: string, row: RowValues, comment: string) =>
  api.post<{ rows: number }>(`${pathOf(id)}/rows`, { rows: [row], comment: withComment(comment) })

export const changeRow = (id: string, key: RowValues, values: RowValues, comment: string) =>
  api.patch<{ rows: number }>(`${pathOf(id)}/rows`, { key, values, comment: withComment(comment) })

export const removeRow = (id: string, key: RowValues, comment: string) =>
  api.post<{ rows: number }>(`${pathOf(id)}/rows/delete`, { key, comment: withComment(comment) })

/** Asks what an import would do, or what keeps it from being made. Nothing is changed. */
export const checkImport = (id: string, request: ImportRequest) =>
  api.post<ImportResult>(`${pathOf(id)}/rows/import?preview=true`, request)

/**
 * Makes an import. One that is not made is answered as an error that carries what a check
 * would have said. That is what is returned for it, so a page shows what is wrong the same
 * way wherever it was found.
 */
export async function importRows(id: string, request: ImportRequest): Promise<ImportResult> {
  try {
    return await api.post<ImportResult>(`${pathOf(id)}/rows/import`, request)
  } catch (error) {
    const said = error instanceof ApiError ? error.problem?.import : undefined
    if (typeof said === 'object' && said !== null && Array.isArray((said as ImportResult).problems)) {
      return said as ImportResult
    }

    throw error
  }
}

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

/** Reads what was done to the definition of a reference, the latest first. */
export const getDefinitionChanges = (id: string) => api.get<DefinitionChange[]>(`${pathOf(id)}/definition-changes`)
