import { ApiError, api } from './client'
import type { ValueKind } from './semantic'

// The report endpoints of the API, with the shapes they take and return. A report travels as
// one document. Its queries are questions to the semantic layer, which the pages here neither
// read nor change: a query is kept as it was written.

/** How a value is shown: as a whole number, or as a share of a whole. Left out, as its kind is. */
export type ReportFormat = 'integer' | 'percent'

/** Elements one after another, in the order they are read. */
export interface FlowElement {
  id: string
  kind: 'flow'
  children: ReportElement[]
}

/** One number with a title: an output of the one row the root of a query gives. */
export interface MetricElement {
  id: string
  kind: 'metric'
  title: string
  query: string
  node: string
  output: string
  format?: ReportFormat
}

/** One column of a level of a table. */
export interface TableColumn {
  output: string
  label: string
  format?: ReportFormat
}

/** The rows of one node of a query as a table shows them. */
export interface TableLevel {
  node: string
  columns: TableColumn[]
}

/** Rows with columns, in which a row opens into the rows of the next level. */
export interface TableElement {
  id: string
  kind: 'table'
  title: string
  query: string
  levels: TableLevel[]
}

export type ReportElement = FlowElement | MetricElement | TableElement

/**
 * One query a parameter narrows, and the way from its rows to what the parameter is about: in
 * version 3 of the format a `path` of fields with a dot between them, such as
 * `orders.lines.product`, and in version 2 a `field` of the rows themselves.
 */
export interface ParameterBinding {
  query: string
  path?: string
  field?: string
  /** For a path of more than one field: whether a row that leads to nothing that is left is left out. */
  requireMatch?: boolean
}

/**
 * A period whoever reads the report may set: it narrows each query it is bound to by a date,
 * to the rows whose date is a day in the period, or to what a row leads to of which it is.
 * The report says that there is one and what it narrows, and never the days, which are sent
 * with each page that is read.
 */
export interface DateRangeParameter {
  id: string
  kind: 'dateRange'
  label: string
  bindings: ParameterBinding[]
}

/**
 * Some entities of one population whoever reads the report may choose, by their keys: some
 * products. It narrows each query it is bound to by a field that leads to one such entity.
 * The report says that there is one and what it narrows, and never what is chosen.
 */
export interface SelectionParameter {
  id: string
  kind: 'selection'
  label: string
  /** The plural ID of the population whose entities are chosen. */
  population: string
  bindings: ParameterBinding[]
}

/** What a reader may set of a report. */
export type ReportParameter = DateRangeParameter | SelectionParameter

/** A period that is set: a first and a last day, both taken, each written as `2026-03-02`. */
export interface DateRange {
  from: string
  through: string
}

/** The key of an entity that is chosen, as the options of its selection give it: a text, or a whole number. */
export type SelectionKey = string | number

/** What is set of the parameters of a report, by the ID of each that is set: a period, or the keys that are chosen. */
export type ReportValues = Record<string, DateRange | SelectionKey[]>

/** A report as it is kept and sent. */
export interface ReportDefinition {
  /** 1, 2 for a report that says one period bound to a field of its rows, or 3 for one whose parameters are bound by a path. */
  schemaVersion: number
  id: string
  title: string
  /** What a reader may set. Said by a report of version 2 or 3. */
  parameters?: ReportParameter[]
  /** The questions it asks, each a query of the semantic layer under an ID of its own. */
  queries: { id: string; query: unknown }[]
  root: ReportElement
}

/** Something wrong with a report: where, and what to put right. */
export interface ReportError {
  code: string
  /** Where it is, as a path into the definition, such as `$.root.children[1].levels[2].columns[2].output`. */
  path: string
  element?: string
  query?: string
  node?: string
  message: string
}

/** A report in the list. */
export interface ReportSummary {
  id: string
  title: string
  revision: number
  /** Whether it holds against the semantic layer as it is now. */
  holds: boolean
}

/** A report as it is kept now. */
export interface SavedReport {
  id: string
  /** The number of its latest revision, which a change to it says as the one it was made from. */
  revision: number
  definition: ReportDefinition
  holds: boolean
  /** What is wrong with it now, when it no longer holds. */
  errors: ReportError[]
}

/** What checking a definition found. */
export interface ReportCheck {
  holds: boolean
  errors: ReportError[]
}

/** One entry of the history of a report. */
export interface ReportRevision {
  revision: number
  change: 'Registered' | 'Changed' | 'Removed'
  /** What it said from then on. Null when it was removed. */
  definition: ReportDefinition | null
  changedAt: string
  changedBy: string | null
  comment: string | null
}

/** A value of the data. A whole number and a decimal come as text, so that no digit is lost. */
export type ReportValue = string | number | boolean | null

/** A row a page is asked under: the node it is a row of, and what tells it from the other rows, as a page gave it. */
export interface RowKey {
  node: string
  identity: Record<string, ReportValue>
}

/** One page of the rows of a node of a query. */
export interface ReportPage {
  node: string
  columns: { id: string; kind: ValueKind | null; nullable: boolean }[]
  rows: { identity: Record<string, ReportValue>; values: Record<string, ReportValue> }[]
  /** The nodes a row opens into. */
  children: { node: string; scope: string; through: string | null }[]
  offset: number
  limit: number
  hasMore: boolean
  /** A mark of the definitions the page was read under. The rows under a row are asked for with it. */
  version: string | null
}

/**
 * Where the pages of a report are read from: a kept report at the revision it was read at,
 * or a definition that is not saved. A kept report that was saved again since is not read
 * from: the page is refused, and says the revision the report is at.
 */
export type ReportSource = { report: string; revision: number } | { definition: ReportDefinition }

/** Which rows of a node are asked for. */
export interface PageRequest {
  query: string
  node: string
  ancestors: RowKey[]
  offset: number
  limit: number
  version?: string
  /** What is set of the parameters that narrow the query. Left out when nothing is. */
  values?: ReportValues
}

/** One entity that can be chosen of a selection. */
export interface ReportOption {
  /** What the values of a page take for it. */
  key: SelectionKey
  /** What stands for the entity where it is shown. Left out where its population names nothing for that: it is then shown by its key. */
  label?: ReportValue
}

/** One page of what can be chosen of a selection, in the order of the labels. */
export interface ReportOptionsPage {
  parameter: string
  population: string
  options: ReportOption[]
  offset: number
  limit: number
  hasMore: boolean
}

/** Which of the entities that can be chosen are asked for. */
export interface OptionsRequest {
  /** The ID of a selection the report declares. */
  parameter: string
  /** What was typed to find an entity by its label or its key. Left out for all of them. */
  search?: string
  offset: number
  limit: number
}

export const reportKeys = {
  all: ['reports'] as const,
  list: ['reports', 'list'] as const,
  one: (id: string) => ['reports', 'one', id] as const,
  history: (id: string) => ['reports', 'history', id] as const,
  /** Every page of one source, which are read again together when the rows above one are no longer there. */
  pages: (source: string) => ['reports', 'pages', source] as const,
  page: (source: string, request: PageRequest) =>
    [
      'reports',
      'pages',
      source,
      request.query,
      request.node,
      JSON.stringify(request.ancestors),
      request.offset,
      request.limit,
      // Rows read with one period set, or some products chosen, are never shown for another: each is read and kept under what was set.
      JSON.stringify(request.values ?? null),
    ] as const,
  /** What can be chosen of one selection of one source, as it was found by what was typed. */
  options: (source: string, parameter: string, search: string) => ['reports', 'options', source, parameter, search] as const,
}

const reportPath = (id: string) => `/reports/${encodeURIComponent(id)}`
const why = (comment: string) => (comment.trim() === '' ? undefined : comment.trim())

export const listReports = () => api.get<ReportSummary[]>('/reports')

export const getReport = (id: string) => api.get<SavedReport>(reportPath(id))

export const getReportHistory = (id: string) => api.get<ReportRevision[]>(`${reportPath(id)}/history`)

/** Checks a definition that is not saved. What is wrong with it is an answer, not a failure. */
export const describeReport = (definition: unknown) => api.post<ReportCheck>('/reports/describe', { definition })

/**
 * Registers a report, or gives one another definition. A change says the revision it was
 * made from, and a new report says none.
 *
 * `id` is the report that is saved: the one that was opened, for a change, and never the ID
 * the definition happens to say, so that what was written for one report is not saved over
 * another. The server refuses a definition of another ID.
 */
export const saveReport = (id: string, definition: ReportDefinition, basedOn: number | null, comment: string) =>
  api.put<{ id: string; revision: number; changed: boolean }>(reportPath(id), {
    definition,
    basedOn,
    comment: why(comment),
  })

export const removeReport = (id: string, basedOn: number, comment: string) =>
  api.delete<void>(
    `${reportPath(id)}?basedOn=${basedOn}${comment.trim() === '' ? '' : `&comment=${encodeURIComponent(comment.trim())}`}`,
  )

/** Reads one page of the rows of a node. */
export const getReportPage = (source: ReportSource, request: PageRequest) =>
  api.post<ReportPage>('/reports/pages', { ...source, ...request })

/** Reads one page of what can be chosen of a selection the report declares, as whoever asks may read it. */
export const getReportOptions = (source: ReportSource, request: OptionsRequest) =>
  api.post<ReportOptionsPage>('/reports/options', { ...source, ...request })

/** What is wrong with a report that was refused, when the refusal lists it. */
export function errorsOf(error: unknown): ReportError[] {
  const errors = error instanceof ApiError ? error.problem?.errors : undefined
  return Array.isArray(errors) ? (errors as ReportError[]) : []
}

/** The revision a report is at, when a change was refused because it was made from another. Null for any other error. */
export function latestOf(error: unknown): number | null {
  const latest = error instanceof ApiError && error.status === 409 ? error.problem?.latest : undefined
  return typeof latest === 'number' ? latest : null
}

/**
 * The revision a kept report is at, when a page of it was refused because the report was
 * saved again since the revision the page was asked of. Null for any other error.
 */
export function revisionChangeOf(error: unknown): { report: string; latest: number } | null {
  if (!(error instanceof ApiError) || error.code !== 'ReportRevisionChanged') return null
  const { report, latest } = error.problem ?? {}
  return typeof report === 'string' && typeof latest === 'number' ? { report, latest } : null
}

/** Whether a page was refused because the rows it was asked under are no longer what they were. */
export function isStalePath(error: unknown): boolean {
  return error instanceof ApiError && (error.code === 'PathNotFound' || error.code === 'StaleRequest')
}
