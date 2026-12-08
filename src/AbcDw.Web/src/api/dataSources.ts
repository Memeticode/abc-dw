import { api } from './client'
import type { DataKind } from './dataKinds'
import type { Preview } from './preview'
import type { RowSet, Sort } from './references'

// The data source endpoints of the API, with the shapes they take and return.

/**
 * How the data of a source is reached: `ExistingRelations` for tables and views that are
 * already in this database, `LinkedDatabase` for those of a database on another server,
 * read through a connection.
 */
export type DataSourceType = 'ExistingRelations' | 'LinkedDatabase'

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
  /** The connection the source is read through, or null when it reads this database. */
  connectionId: string | null
  /** The database on the connection's server that the source reads, or null when it reads this database. */
  database: string | null
  datasetCount: number
  /** Its datasets, in order of their IDs, each with the relation that supplies its rows. */
  datasets: { id: string; backingRelation: RelationName }[]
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
  connectionId: string | null
  database: string | null
  datasets: DatasetSummary[]
}

/** What a new source is to be. Without a connection it reads this database. */
export interface NewDataSource {
  id: string
  connectionId?: string
  database?: string
}

/** What a source looks like at the moment it was asked. */
export interface DataSourceState {
  /** Whether the source's database answered. Always true for a source that reads this database. */
  reached: boolean
  /** Why it was not reached, or null when it was. */
  error: string | null
  /** What no longer agrees between the source as it was recorded and the database, in words. */
  problems: string[]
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

/** Which page of rows to read, and in which order. Without a sort they come in the order of the first column. */
export interface RowsPageRequest {
  limit: number
  offset: number
  sort: Sort | null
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
  state: (id: string) => ['data-sources', id, 'state'] as const,
  relations: (id: string) => ['data-sources', id, 'relations'] as const,
  relationColumns: (id: string, relation: RelationName) =>
    ['data-sources', id, 'relations', relation.schema, relation.name] as const,
  dataset: (id: string, datasetId: string) => ['data-sources', id, 'datasets', datasetId] as const,
  // Not under the dataset's own key: the rows are read apart from what was registered.
  datasetRows: (id: string, datasetId: string, request: RowsPageRequest) =>
    ['data-sources', id, 'dataset-rows', datasetId, request] as const,
  relationRows: (id: string, relation: RelationName, request: RowsPageRequest) =>
    ['data-sources', id, 'relation-rows', relation.schema, relation.name, request] as const,
}

const pathOf = (id: string) => `/data-sources/${encodeURIComponent(id)}`

const datasetPathOf = (id: string, datasetId: string) => `${pathOf(id)}/datasets/${encodeURIComponent(datasetId)}`

export const listDataSources = () => api.get<DataSourceSummary[]>('/data-sources')

export const getDataSource = (id: string) => api.get<DataSource>(pathOf(id))

export const getDataSourceState = (id: string) => api.get<DataSourceState>(`${pathOf(id)}/state`)

export const createDataSource = (source: NewDataSource) => api.post<DataSource>('/data-sources', source)

export const previewDropDataSource = (id: string) => api.delete<Preview>(`${pathOf(id)}?preview=true`)

export const dropDataSource = (id: string) => api.delete<void>(pathOf(id))

/** The relations that can be registered under a data source: those of this database, or of the database it reads. */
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

function pageQuery(request: RowsPageRequest) {
  const query = new URLSearchParams({ limit: String(request.limit), offset: String(request.offset) })
  if (request.sort) {
    query.set('sort', `${request.sort.descending ? '-' : ''}${request.sort.column}`)
  }

  return query
}

/** A page of the rows a dataset's view returns. */
export const getDatasetRows = (id: string, datasetId: string, request: RowsPageRequest) =>
  api.get<RowSet>(`${datasetPathOf(id, datasetId)}/rows?${pageQuery(request)}`)

/** A page of the rows of a relation that could be registered, as it is now. Nothing is registered by reading it. */
export const getRelationRows = (id: string, relation: RelationName, request: RowsPageRequest) =>
  api.get<RowSet>(
    `${pathOf(id)}/relations/${encodeURIComponent(relation.schema)}/${encodeURIComponent(relation.name)}/rows?${pageQuery(request)}`,
  )

/** What registering several relations at once would do: each under its name in lower case, with every column that can be used. */
export const previewRegisterDatasets = (id: string, relations: RelationName[]) =>
  api.post<Preview>(`${pathOf(id)}/dataset-batches?preview=true`, { relations })

export const registerDatasets = (id: string, relations: RelationName[]) =>
  api.post<DataSource>(`${pathOf(id)}/dataset-batches`, { relations })

export const previewRemoveDataset = (id: string, datasetId: string) =>
  api.delete<Preview>(`${datasetPathOf(id, datasetId)}?preview=true`)

export const removeDataset = (id: string, datasetId: string) => api.delete<void>(datasetPathOf(id, datasetId))
