import { api } from './client'
import type { DataKind } from './dataKinds'
import type { RelationName } from './dataSources'
import type { Preview } from './preview'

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

/** What the database says a SELECT statement returns and reads. */
export interface TransformationInspection {
  columns: TransformationColumn[]
  reads: TransformationRead[]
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
}

export interface RefreshRun {
  id: string
  scope: 'Selected' | 'SelectedWithUpstream' | 'All'
  reload: boolean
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
}

export interface Transformation extends TransformationSummary {
  sql: string
  columns: TransformationColumn[]
  idColumns: string[]
  /** The table its rows are published in. */
  table: RelationName
  reads: TransformationRead[]
  /** The transformations whose input reads its table. */
  readBy: string[]
  /** What no longer agrees between what was registered and the database, in words. */
  problems: string[]
}

/** A definition to register, or what a registered one is to become. */
export interface TransformationDraft {
  id: string
  name: string | null
  description: string | null
  sql: string
  columns: TransformationColumn[]
  idColumns: string[]
}

export interface Page<T> {
  items: T[]
  totalCount: number
}

/** What to refresh. Without an ID, every transformation. */
export interface RefreshRequest {
  transformationId?: string
  withUpstream?: boolean
  reload?: boolean
}

const path = (id: string) => `/transformations/${encodeURIComponent(id)}`

export const listTransformations = () => api.get<TransformationSummary[]>('/transformations')
export const getTransformation = (id: string) => api.get<Transformation>(path(id))
export const inspectSql = (sql: string) => api.post<TransformationInspection>('/transformations/inspect', { sql })
export const registerTransformation = (draft: TransformationDraft) => api.post<Transformation>('/transformations', draft)
export const previewRegisterTransformation = (draft: TransformationDraft) =>
  api.post<Preview>('/transformations?preview=true', draft)
export const changeTransformation = (draft: TransformationDraft) => api.put<Transformation>(path(draft.id), draft)
export const previewChangeTransformation = (draft: TransformationDraft) =>
  api.put<Preview>(`${path(draft.id)}?preview=true`, draft)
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

/**
 * The keys under which answers are cached. Everything about transformations is under
 * ['transformations'] and every run under ['refreshes'], so a refresh makes both stale in one go.
 */
export const transformationKeys = {
  all: ['transformations'] as const,
  one: (id: string) => ['transformations', id] as const,
  executions: (id: string, limit: number, offset: number) => ['transformations', id, 'executions', limit, offset] as const,
  runs: ['refreshes'] as const,
  runPage: (limit: number, offset: number) => ['refreshes', 'page', limit, offset] as const,
  run: (id: string) => ['refreshes', id] as const,
}
