import { api } from './client'
import type { DataKind } from './dataKinds'
import type { Preview } from './preview'

// The data source endpoints of the API, with the shapes they take and return.

/** How the data of a source is reached. For now only relations that are already in the database. */
export type DataSourceType = 'ExistingRelations'

/** The schema and name of a table, a view, or anything else rows can be read from. */
export interface RelationName {
  schema: string
  name: string
}

export interface DataSourceSummary {
  id: string
  type: DataSourceType
  /** The schema that holds the view of each of its datasets: source_ and its ID. */
  schema: string
  datasetCount: number
}

export interface DatasetSummary {
  id: string
  /** The view that transformations read. */
  relation: RelationName
  /** The relation that supplies the rows. */
  backingRelation: RelationName
  columnCount: number
}

export interface DataSource {
  id: string
  type: DataSourceType
  schema: string
  datasets: DatasetSummary[]
}

export type RelationKind = 'Table' | 'View' | 'MaterializedView' | 'ForeignTable' | 'Synonym'

/** A relation in the database that can be registered as a dataset. */
export interface Relation extends RelationName {
  kind: RelationKind
}

/** A column of a relation that can be registered. */
export interface RelationColumn {
  name: string
  /** The engine's own name for the column's type. */
  typeName: string
  /** The kind of value the column would have in a dataset, or null when it cannot be part of one. */
  dataKind: DataKind | null
  isNullable: boolean | null
  /** The size the column would be registered with: a max length for text, digits in all and after the point for a decimal. */
  maxLength: number | null
  precision: number | null
  scale: number | null
  /** Why the column cannot be part of a dataset, or null when it can. */
  unusable: string | null
}

/** A column a dataset is to have: the column of the relation it reads, and the name it gets. */
export interface DatasetColumnChoice {
  name: string
  backingColumn: string
}

export interface RegisterDatasetRequest {
  id: string
  backingRelation: RelationName
  columns: DatasetColumnChoice[]
}

export interface DatasetColumn {
  name: string
  backingColumn: string
  /** The kind of value that was registered for the column. */
  dataKind: DataKind
  isNullable: boolean
  maxLength: number | null
  precision: number | null
  scale: number | null
}

export interface Dataset {
  sourceId: string
  id: string
  relation: RelationName
  backingRelation: RelationName
  columns: DatasetColumn[]
  /** What no longer agrees between the registration and the database, in words. Empty when everything agrees. */
  problems: string[]
}

/** A relation's schema and name as one text, such as `source_erp.orders`. */
export const relationText = (relation: RelationName) => `${relation.schema}.${relation.name}`

/**
 * The keys under which answers are cached. Everything about one data source is under
 * ['data-sources', id], so registering or removing a dataset makes all of that stale in one go.
 */
export const dataSourceKeys = {
  all: ['data-sources'] as const,
  source: (id: string) => ['data-sources', id] as const,
  definition: (id: string) => ['data-sources', id, 'definition'] as const,
  relations: (id: string) => ['data-sources', id, 'relations'] as const,
  relationColumns: (id: string, relation: RelationName) =>
    ['data-sources', id, 'relations', relation.schema, relation.name] as const,
  dataset: (id: string, datasetId: string) => ['data-sources', id, 'datasets', datasetId] as const,
}

const pathOf = (id: string) => `/data-sources/${encodeURIComponent(id)}`

const datasetPathOf = (id: string, datasetId: string) => `${pathOf(id)}/datasets/${encodeURIComponent(datasetId)}`

export const listDataSources = () => api.get<DataSourceSummary[]>('/data-sources')

export const getDataSource = (id: string) => api.get<DataSource>(pathOf(id))

export const createDataSource = (id: string) => api.post<DataSource>('/data-sources', { id })

export const previewDropDataSource = (id: string) => api.delete<Preview>(`${pathOf(id)}?preview=true`)

export const dropDataSource = (id: string) => api.delete<void>(pathOf(id))

/** The relations in the database that can be registered under a data source. */
export const listRelations = (id: string) => api.get<Relation[]>(`${pathOf(id)}/relations`)

/** The columns of such a relation, with the kind each would have in a dataset. */
export const getRelationColumns = (id: string, relation: RelationName) =>
  api.get<RelationColumn[]>(
    `${pathOf(id)}/relations/${encodeURIComponent(relation.schema)}/${encodeURIComponent(relation.name)}/columns`,
  )

export const previewRegisterDataset = (id: string, request: RegisterDatasetRequest) =>
  api.post<Preview>(`${pathOf(id)}/datasets?preview=true`, request)

export const registerDataset = (id: string, request: RegisterDatasetRequest) =>
  api.post<Dataset>(`${pathOf(id)}/datasets`, request)

export const getDataset = (id: string, datasetId: string) => api.get<Dataset>(datasetPathOf(id, datasetId))

export const previewRemoveDataset = (id: string, datasetId: string) =>
  api.delete<Preview>(`${datasetPathOf(id, datasetId)}?preview=true`)

export const removeDataset = (id: string, datasetId: string) => api.delete<void>(datasetPathOf(id, datasetId))
