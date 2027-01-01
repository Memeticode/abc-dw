import { api } from './client'
import type { DataKind } from './dataKinds'
import type { RelationName, RowsPageRequest } from './dataSources'
import type { Preview } from './preview'
import type { TagColor } from './transformationTags'
import { rowsQuery, type CheckCondition, type IndexColumn, type RowSet } from './references'
import type { ValidationStatus, ValidationSummary } from './validations'

// The transformation and refresh endpoints of the API, with the shapes they take and return.

/** A column of a transformation's table, as the API reads and writes it. */
export interface TransformationColumn {
  name: string
  dataKind: DataKind
  isNullable: boolean
  maxLength: number | null
  precision: number | null
  scale: number | null
}

/** Something an input reads: a dataset of a source, a reference, or another transformation. */
export interface TransformationRead {
  kind: 'SourceDataset' | 'Reference' | 'Transformation'
  id: string
  /** The data source of a dataset. Null for the other kinds. */
  sourceId: string | null
  relation: RelationName
}

/** Something an input may read, with the columns it has. */
export interface TransformationReadable extends TransformationRead {
  columns: TransformationColumn[]
}

/**
 * Transformations and what they read, as a graph. Of one transformation it is the chains it
 * is part of: itself first, then everything it is built on, then every transformation built
 * on it. Of a dataset it is the dataset first, then every transformation built on it, the
 * nearest first. Of a data source it is its datasets that a transformation reads, then the
 * transformations built on them. Of a reference it is its table, then the table that records
 * its changes when a transformation reads that, then what is built on them. Of all of them it is every transformation, then the datasets
 * and references they read.
 */
export interface TransformationGraph {
  nodes: TransformationRead[]
  edges: { read: RelationName; reader: RelationName }[]
}

/** One revision of a transformation: what produced its rows from when it was made until the next. */
export interface TransformationRevision {
  revision: number
  sql: string
  createdAt: string
  createdBy: string | null
  /** Why it was made, in the words of whoever made it. */
  comment: string | null
  /** The columns it gave the table, or null for a revision made before the columns of each were kept. */
  columns: TransformationColumn[] | null
  mergeKeyColumns: string[]
  /** The name of the identity key the table had from this revision on, or null when it had none. */
  identityColumn: string | null
  /** The incremental SQL it had, a piece for each tag of its SQL. Empty when it had none. */
  incremental: IncrementalPiece[]
}

/**
 * A piece of incremental SQL: what stands where a tag of a transformation's SQL is when the
 * transformation is refreshed incrementally. The name is the one of its tag, as in
 * {incremental:name}, and null for the tag without one, {incremental}.
 */
export interface IncrementalPiece {
  name: string | null
  sql: string
}

/**
 * What an entry in the record of a transformation's changes says was done. Existing says
 * that nothing was: the transformation was there before changes were kept, and the entry is
 * what it was then. IndexAdded and IndexDropped are about an index of its table, and
 * ConstraintAdded and ConstraintDropped about a constraint of it. They leave the
 * transformation as it was.
 */
export type TransformationChangeKind =
  | 'Existing'
  | 'Registered'
  | 'Changed'
  | 'IndexAdded'
  | 'IndexDropped'
  | 'ConstraintAdded'
  | 'ConstraintDropped'
  | 'TagsChanged'

/**
 * One entry in the record of what was done to a transformation, with what it was called and
 * which revision it was at from then on. The SQL and the columns of that revision are with
 * the revision.
 */
export interface TransformationChange {
  /** Which entry of the transformation it is: 1 for its first. */
  sequence: number
  kind: TransformationChangeKind
  /** What it was called from then on. Null when it had no name but its ID. */
  name: string | null
  description: string | null
  /** The revision it was at from then on: higher than in the entry before when the SQL or the columns were changed. */
  revision: number
  changedAt: string
  changedBy: string | null
  /** Why, when whoever did it said so. */
  comment: string | null
  /** The index an entry of the kind IndexAdded or IndexDropped is about, also once it is gone. Null for another kind. */
  index: TransformationIndex | null
  /** The constraint an entry of the kind ConstraintAdded or ConstraintDropped is about, also once it is gone. Null for another kind. */
  constraint: TransformationConstraint | null
  /**
   * The transformations whose tables a change cleared, its own first, for a change its table
   * could not take with its rows in it. Empty otherwise.
   */
  clearedTables: string[]
  /**
   * The tags it was given by what the entry says was done, by the names they had then. An entry
   * of the kind TagsChanged did nothing else, and one that says it was registered or changed
   * can have given and taken tags as well. Empty otherwise.
   */
  tagsAdded: string[]
  /** The tags that were taken from it, by the names they had then. Empty otherwise. */
  tagsRemoved: string[]
}

/** A tag a transformation is marked with, as it is said with the transformation. */
export interface TransformationMark {
  /** The number that stands for the tag. */
  id: number
  name: string
  description: string | null
  color: TagColor | null
}

/**
 * What kind of rule a constraint of a transformation's table is: columns that are unique
 * together, a check every row meets, or a foreign key by which every row refers to a row of a
 * reference or of another transformation.
 */
export type TransformationConstraintKind = 'Unique' | 'Check' | 'ForeignKey'

/** What a foreign key of a transformation's table refers to: the key of a reference, or a key of another transformation. */
export interface ForeignKeyTarget {
  kind: 'Reference' | 'Transformation'
  id: string
  /** The columns of the key, paired in order with the columns of the foreign key. */
  columns: string[]
  /** The table of the reference or of the transformation. */
  table: RelationName
}

/**
 * A constraint of a transformation's table, beyond its key and its merge key: a rule its rows
 * keep. A refresh whose rows would break it fails, and the table stays as it was.
 */
export interface TransformationConstraint {
  /**
   * The name the constraint has in the database, which AbcDw made up. It says nothing of the
   * constraint and is shown nowhere: it is what the constraint is dropped by.
   */
  name: string
  kind: TransformationConstraintKind
  /** The columns that are unique together, the ones a check reads, or the ones that refer to another table. */
  columns: string[]
  /**
   * What it asks, in words, such as `customer is unique`, `amount is at least 0` or
   * `customer_id refers to customer_id of transformation 'customers'`.
   */
  description: string
  /** What a check asks of every row. Null for the other kinds. */
  condition: CheckCondition | null
  /** What a foreign key refers to. Null for the other kinds. */
  target: ForeignKeyTarget | null
}

/** A constraint to give the table of a transformation, which AbcDw names. */
export type NewTransformationConstraint =
  | { kind: 'Unique'; columns: string[] }
  | { kind: 'Check'; condition: CheckCondition }
  | { kind: 'ForeignKey'; columns: string[]; target: Pick<ForeignKeyTarget, 'kind' | 'id' | 'columns'> }

/** An index of a transformation's table, beyond the ones that keep its key and its merge key. */
export interface TransformationIndex {
  /**
   * The name the index has in the database, which AbcDw made up. It says nothing of the index
   * and is shown nowhere: it is what the index is dropped by.
   */
  name: string
  /** What the index is ordered by, most significant first. */
  columns: IndexColumn[]
}

/** What the database says a SELECT statement returns and reads, with the two queries that come of it. */
export interface TransformationInspection {
  columns: TransformationColumn[]
  reads: TransformationRead[]
  /** The full query: the SQL with every tag of incremental SQL left out. It is what was looked at. */
  fullSql: string
  /** The incremental query: the SQL with each tag replaced by its piece. Null when no incremental SQL was given. */
  incrementalSql: string | null
}

export type RefreshStatus = 'Pending' | 'Running' | 'Succeeded' | 'Failed' | 'Skipped' | 'Cancelled' | 'Interrupted'

/** What one transformation did in a refresh run. */
export interface RefreshExecution {
  id: string
  runId: string
  runStartedAt: string
  transformationId: string
  position: number
  /** False when it is part of the run only because a transformation that was asked for reads it. */
  requested: boolean
  revision: number
  status: RefreshStatus
  startedAt: string | null
  completedAt: string | null
  /** Why it did not succeed. */
  reason: string | null
  rowsRead: number | null
  rowsAdded: number | null
  rowsChanged: number | null
  /** How many rows of its table it deleted, because its input no longer returned them. */
  rowsDeleted: number | null
  /** How many rows its table held when its turn came, before anything was loaded. Null when it did not get as far as counting them. */
  rowsBefore: number | null
  /** How many rows its table held when it published its rows. Null when it published nothing, and its table holds what it held. */
  rowsAfter: number | null
  /**
   * How many validations its transformation had when they were checked against the rows it
   * published. Null when it published nothing, and when they were not all checked: they are
   * still being checked, or the run was stopped before they all were.
   */
  validations: number | null
  /** How many of them that are warnings did not pass. Null like `validations`. */
  validationWarnings: number | null
  /** How many of them that are errors did not pass. Null like `validations`. */
  validationErrors: number | null
  /** What that comes to. Null like `validations`, and when there were none. */
  validationStatus: ValidationStatus | null
  /**
   * Which load it ran, or was running when it ended without publishing. Null when it did not
   * get as far as choosing, and for one that was recorded before the two were told apart.
   */
  load: RefreshType | null
  /** Why it reloaded although its run was asked to refresh incrementally. Null when it did what its run was asked. */
  reloadReason: ReloadReason | null
}

/**
 * Why a transformation was reloaded in an incremental run: it has no incremental SQL, its table
 * held no rows, or the rows its table held were not published by its current definition.
 */
export type ReloadReason = 'NoIncrementalSql' | 'EmptyTable' | 'DefinitionChanged'

/**
 * What a run was asked to refresh: the transformations that were chosen, with what they read
 * (upstream), what reads them (downstream), or both, each directly or through others, or
 * every transformation there is.
 */
export type RefreshScope =
  | 'Selected'
  | 'SelectedWithUpstream'
  | 'SelectedWithDownstream'
  | 'SelectedWithUpstreamAndDownstream'
  | 'All'

/**
 * How a refresh brings a table up to date. A reload brings it to exactly what the
 * transformation's SQL returns: rows are added, changed, and deleted. An incremental refresh
 * adds and changes the rows the transformation's incremental SQL lets through, and deletes none.
 */
export type RefreshType = 'Reload' | 'Incremental'

/**
 * How many of the transformations a run covers: All when it covers every transformation there
 * was, whether everything was asked for or the several that were named came to all of them,
 * Single when it covers one transformation that was asked for, and Some when it covers several
 * but not all.
 */
export type RefreshCoverage = 'All' | 'Some' | 'Single'

/** One refresh that was asked for, with what came of it for each transformation it covered. */
export interface RefreshRun {
  id: string
  /** How it was asked to refresh. What each transformation did is its execution's `load`. */
  type: RefreshType
  coverage: RefreshCoverage
  scope: RefreshScope
  requestedBy: string | null
  comment: string | null
  status: RefreshStatus
  startedAt: string
  completedAt: string | null
  /** When it was asked to stop. A run that is still running then has yet to see the request. */
  cancelRequestedAt: string | null
  executions: RefreshExecution[]
}

/** What the table of a transformation holds: the outcome of the last refresh of it that succeeded. */
export interface Publication {
  revision: number
  executionId: string
  publishedAt: string
  rowCount: number
}

export interface TransformationSummary {
  id: string
  name: string | null
  description: string | null
  revision: number
  publication: Publication | null
  latestExecution: RefreshExecution | null
  /** How its validations stand now. */
  validations: ValidationSummary
  /**
   * That a change cleared its table and it has not been refreshed since, whatever its latest
   * execution says. Null otherwise.
   */
  cleared: TableCleared | null
  /** The tags it is marked with, in order of their names. They are no tags of incremental SQL. */
  tags: TransformationMark[]
}

/** That a change cleared the table of a transformation, which has not been refreshed since. */
export interface TableCleared {
  /** The transformation that was changed: this one, or one whose rows its rows referred to. */
  byTransformationId: string
  at: string
  by: string | null
}

export interface Transformation extends TransformationSummary {
  sql: string
  columns: TransformationColumn[]
  mergeKeyColumns: string[]
  /**
   * The name of its identity key, or null when it has none: a column the database numbers, which
   * is the table's primary key. The SQL does not return it, so it is not among `columns`.
   */
  identityColumn: string | null
  /** The indexes its table was given, in the order they were added. */
  indexes: TransformationIndex[]
  /** The constraints its table was given, in the order they were added. */
  constraints: TransformationConstraint[]
  /** The table its rows are published in. */
  table: RelationName
  reads: TransformationRead[]
  /** The transformations whose input reads its table. */
  readBy: string[]
  /** What no longer agrees between what was registered and the database, in words. */
  problems: string[]
  /** Its incremental SQL, a piece for each tag of its SQL in the order the tags first stand there. Empty when it has none. */
  incremental: IncrementalPiece[]
  /** Its incremental query: its SQL with each tag replaced by its piece. Null when it has no incremental SQL. */
  incrementalSql: string | null
  /** Its full query: its SQL with every tag left out. */
  fullSql: string
  /**
   * The environment variables its SQL names that were given another value since its table was
   * last loaded whole, each with the value the rows were loaded with. Empty when the table
   * holds what the present values produce.
   */
  earlierValues: EarlierValue[]
}

/** An earlier value of an environment variable that the table of a transformation still holds rows of. */
export interface EarlierValue {
  variable: string
  kind: string
  /** The value the variable had when the table was last loaded whole, as it is written. */
  value: string
  /** When the variable was given another value. */
  changedAt: string
}

/** A definition to register, or what a registered one is to become. */
export interface TransformationDraft {
  id: string
  name: string | null
  description: string | null
  sql: string
  columns: TransformationColumn[]
  mergeKeyColumns: string[]
  /** The name of the identity key the table is to have, or null for none. One that it has stays as it is. */
  identityColumn: string | null
  /** Its incremental SQL, a piece for each tag of its SQL. Empty for none, which takes away what it has. */
  incremental: IncrementalPiece[]
  /** The tags it is to be marked with, by their numbers. Empty for none. */
  tagIds: number[]
}

export interface Page<T> {
  items: T[]
  totalCount: number
}

/**
 * What to refresh: everything, or the transformations that are named, with or without every
 * transformation they depend on and every transformation that depends on them. A request has
 * to say one of the two.
 */
export type RefreshRequest = (
  | { all: true }
  | { transformationIds: string[]; withUpstream?: boolean; withDownstream?: boolean }
) & {
  /** Incremental when left out. */
  type?: RefreshType
}

const path = (id: string) => `/transformations/${encodeURIComponent(id)}`

export const listTransformations = () => api.get<TransformationSummary[]>('/transformations')
export const getTransformation = (id: string) => api.get<Transformation>(path(id))
export const inspectSql = (sql: string, incremental: IncrementalPiece[] = [], id = '') =>
  api.post<TransformationInspection>('/transformations/inspect', { sql, incremental, id: id === '' ? null : id })
/** Everything a SELECT statement may read, each with its columns, to offer while SQL is written. */
export const getReadable = () => api.get<TransformationReadable[]>('/transformations/inspect/readable')

/** The first rows a SELECT statement returns, and how many it returns in all. The statement is run for them. */
export const previewSqlRows = (sql: string, limit: number) =>
  api.post<RowSet>(`/transformations/inspect/rows?limit=${limit}`, { sql })

/**
 * Runs the incremental query of a definition against the table of a registered transformation
 * as the table is, and answers with its first rows: what an incremental refresh would add or
 * change now.
 */
export const previewIncrementalRows = (id: string, sql: string, incremental: IncrementalPiece[], limit: number) =>
  api.post<RowSet>(`/transformations/inspect/rows?limit=${limit}`, { id, sql, incremental, incrementalQuery: true })

/** Every transformation with everything any of them reads, to draw as a graph. */
export const getWholeGraph = () => api.get<TransformationGraph>('/transformation-graph')

/** The chains a transformation is part of, to draw as a graph. */
export const getTransformationGraph = (id: string) =>
  api.get<TransformationGraph>(`/transformations/${encodeURIComponent(id)}/graph`)

/** A dataset of a data source with every transformation built on it, to draw as a graph. */
export const getDatasetGraph = (sourceId: string, datasetId: string) =>
  api.get<TransformationGraph>(
    `/transformation-graph/datasets/${encodeURIComponent(sourceId)}/${encodeURIComponent(datasetId)}`,
  )

/** The datasets of a data source that a transformation reads, with every transformation built on them, to draw as a graph. */
export const getSourceGraph = (sourceId: string) =>
  api.get<TransformationGraph>(`/transformation-graph/sources/${encodeURIComponent(sourceId)}`)

/** A reference with every transformation built on it, to draw as a graph. */
export const getReferenceGraph = (id: string) =>
  api.get<TransformationGraph>(`/transformation-graph/references/${encodeURIComponent(id)}`)

/** The revisions of a transformation, the newest first. */
export const listRevisions = (id: string) =>
  api.get<TransformationRevision[]>(`/transformations/${encodeURIComponent(id)}/revisions`)

/** What was done to a transformation, the latest first: that it was registered, and each change to it. */
export const listChanges = (id: string) =>
  api.get<TransformationChange[]>(`/transformations/${encodeURIComponent(id)}/changes`)

/** A page of the rows the table of a transformation holds. */
export const getTransformationRows = (id: string, request: RowsPageRequest) =>
  api.get<RowSet>(`${path(id)}/rows?${rowsQuery(request)}`)

/** Why a change is made, as a request sends it: left out when nothing was said. */
const why = (text: string) => (text.trim() === '' ? undefined : text)

export const registerTransformation = (draft: TransformationDraft, reason = '') =>
  api.post<Transformation>('/transformations', { ...draft, comment: why(reason) })
export const previewRegisterTransformation = (draft: TransformationDraft) =>
  api.post<Preview>('/transformations?preview=true', draft)
/**
 * Changes a transformation, and answers with it as it is afterwards. A change its table cannot
 * take with its rows in it is refused unless `clearTable` allows the table to be cleared, as the
 * warnings of its preview say.
 */
export const changeTransformation = (draft: TransformationDraft, reason = '', clearTable = false) =>
  api.put<Transformation>(path(draft.id), { ...draft, comment: why(reason), clearTable })
export const previewChangeTransformation = (draft: TransformationDraft) =>
  api.put<Preview>(`${path(draft.id)}?preview=true`, draft)

export const previewSetTransformationTags = (id: string, tagIds: number[]) =>
  api.put<Preview>(`${path(id)}/tags?preview=true`, { tagIds })
/** Marks a transformation with the tags given, and with no others, and answers with it as it is afterwards. Its definition stays as it is. */
export const setTransformationTags = (id: string, tagIds: number[], reason = '') =>
  api.put<Transformation>(`${path(id)}/tags`, { tagIds, comment: why(reason) })

const indexPath = (id: string, index: TransformationIndex) => `${path(id)}/indexes/${encodeURIComponent(index.name)}`

export const previewAddTransformationIndex = (id: string, columns: IndexColumn[]) =>
  api.post<Preview>(`${path(id)}/indexes?preview=true`, { columns })

/** Gives the table of the transformation an index, and answers with the transformation as it is afterwards. */
export const addTransformationIndex = (id: string, columns: IndexColumn[], reason = '') =>
  api.post<Transformation>(`${path(id)}/indexes`, { columns, comment: why(reason) })

export const previewDropTransformationIndex = (id: string, index: TransformationIndex) =>
  api.delete<Preview>(`${indexPath(id, index)}?preview=true`)

/** Takes an index away from the table of the transformation, and answers with the transformation as it is afterwards. */
export const dropTransformationIndex = (id: string, index: TransformationIndex, reason = '') =>
  api.delete<Transformation>(`${indexPath(id, index)}${reason.trim() === '' ? '' : `?comment=${encodeURIComponent(reason)}`}`)

const constraintPath = (id: string, constraint: TransformationConstraint) =>
  `${path(id)}/constraints/${encodeURIComponent(constraint.name)}`

export const previewAddTransformationConstraint = (id: string, constraint: NewTransformationConstraint) =>
  api.post<Preview>(`${path(id)}/constraints?preview=true`, constraint)

/**
 * Gives the table of the transformation a constraint, and answers with the transformation as
 * it is afterwards. Refused when rows of the table break it.
 */
export const addTransformationConstraint = (id: string, constraint: NewTransformationConstraint, reason = '') =>
  api.post<Transformation>(`${path(id)}/constraints`, { ...constraint, comment: why(reason) })

export const previewDropTransformationConstraint = (id: string, constraint: TransformationConstraint) =>
  api.delete<Preview>(`${constraintPath(id, constraint)}?preview=true`)

/** Takes a constraint away from the table of the transformation, and answers with the transformation as it is afterwards. */
export const dropTransformationConstraint = (id: string, constraint: TransformationConstraint, reason = '') =>
  api.delete<Transformation>(
    `${constraintPath(id, constraint)}${reason.trim() === '' ? '' : `?comment=${encodeURIComponent(reason)}`}`,
  )

export const removeTransformation = (id: string) => api.delete<void>(path(id))
export const previewRemoveTransformation = (id: string) => api.delete<Preview>(`${path(id)}?preview=true`)
export const listExecutions = (id: string, limit: number, offset: number) =>
  api.get<Page<RefreshExecution>>(`${path(id)}/executions?limit=${limit}&offset=${offset}`)

export const listRuns = (limit: number, offset: number) =>
  api.get<Page<RefreshRun>>(`/refreshes?limit=${limit}&offset=${offset}`)
export const getRun = (id: string) => api.get<RefreshRun>(`/refreshes/${encodeURIComponent(id)}`)
export const startRefresh = (request: RefreshRequest) => api.post<RefreshRun>('/refreshes', request)
export const cancelRun = (id: string) => api.post<RefreshRun>(`/refreshes/${encodeURIComponent(id)}/cancel`)

/** Whether a run or an execution has yet to end, and so is worth asking after again. */
export const isUnderWay = (status: RefreshStatus) => status === 'Running' || status === 'Pending'

/** How long after an execution published its rows a view goes on asking how its validations went. */
const checkingLastsMs = 120_000

/**
 * Whether what is known of an execution may still change by itself: it has yet to end, or it
 * has just published its rows and its validations are still being checked against them. How
 * they went is recorded once they all are, which a view does not wait for longer than two
 * minutes: a run that was stopped meanwhile never records it.
 */
export function isSettling(execution: RefreshExecution | null): boolean {
  if (execution === null) return false
  if (isUnderWay(execution.status)) return true
  return (
    execution.status === 'Succeeded' &&
    execution.validations === null &&
    execution.completedAt !== null &&
    Date.now() - new Date(execution.completedAt).getTime() < checkingLastsMs
  )
}

/**
 * The keys under which answers are cached. Everything about transformations is under
 * ['transformations'] and every run under ['refreshes'], so a refresh makes both stale in one go.
 */
export const transformationKeys = {
  all: ['transformations'] as const,
  one: (id: string) => ['transformations', id] as const,
  readable: ['transformations', 'inspect', 'readable'] as const,
  graph: (id: string) => ['transformations', id, 'graph'] as const,
  /**
   * What is built on a dataset. It is kept with the transformations, so it is read again when
   * one is registered, changed or removed. No transformation has an ID with a hyphen in it.
   */
  datasetGraph: (sourceId: string, datasetId: string) => ['transformations', 'graph-of-dataset', sourceId, datasetId] as const,
  /** What is built on the datasets of a data source, kept with the transformations for the same reason. */
  sourceGraph: (sourceId: string) => ['transformations', 'graph-of-source', sourceId] as const,
  /** What is built on a reference, kept with the transformations for the same reason. */
  referenceGraph: (id: string) => ['transformations', 'graph-of-reference', id] as const,
  /**
   * The whole graph, as it is for the transformations there are. What is registered is part of
   * the key, so the graph is read again when a transformation is added, changed or removed.
   */
  wholeGraph: (registered: string) => ['transformation-graph', registered] as const,
  /** The whole graph as it is now, for working out what a refresh covers. */
  graphNow: ['transformation-graph', 'now'] as const,
  revisions: (id: string, revision: number) => ['transformations', id, 'revisions', revision] as const,
  changes: (id: string) => ['transformations', id, 'changes'] as const,
  rows: (id: string, request: RowsPageRequest) => ['transformations', id, 'rows', request] as const,
  executions: (id: string, limit: number, offset: number) => ['transformations', id, 'executions', limit, offset] as const,
  runs: ['refreshes'] as const,
  runPage: (limit: number, offset: number) => ['refreshes', 'page', limit, offset] as const,
  run: (id: string) => ['refreshes', id] as const,
}
