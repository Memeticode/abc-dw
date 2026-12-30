import { api } from './client'
import type { DataKind } from './dataKinds'
import type { Preview } from './preview'
import { rowsQuery, type RowSet, type RowsRequest } from './references'

// The data source endpoints of the API, with the shapes they take and return.

/**
 * How the data of a source is reached: `ExistingRelations` for tables and views that are
 * already in this database, `LinkedDatabase` for those of a database on another server,
 * read through a connection, and `Directory` for the files of a directory under the directory
 * of a connection to one, whose rows are copied into tables the warehouse keeps.
 */
export type DataSourceType = 'ExistingRelations' | 'LinkedDatabase' | 'Directory'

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
  /** The connection the source is read through, to a server or to a directory, or null when it reads this database. */
  connectionId: string | null
  /** The database on the connection's server that the source reads, or null when it reads this database or is a directory. */
  database: string | null
  /**
   * For a source that is a directory, where its files are from its connection's directory, or
   * empty text for the connection's directory itself. Null for every other source.
   */
  directory: string | null
  /** What the source is and what it holds, or null when it has not been described. */
  description: string | null
  datasetCount: number
  /** Its datasets, in order of their IDs, each with the relation that supplies its rows and its description. */
  datasets: { id: string; backingRelation: RelationName; description: string | null }[]
}

export interface DatasetSummary {
  id: string
  /** The view that transformations read. */
  relation: RelationName
  /** The relation that supplies the rows. */
  backingRelation: RelationName
  columnCount: number
  /** What the dataset holds and what it is for, or null when it has not been described. */
  description: string | null
}

export interface DataSource {
  id: string
  type: DataSourceType
  schema: string
  connectionId: string | null
  database: string | null
  /** For a source that is a directory, where its files are from its connection's directory. Null for every other source. */
  directory: string | null
  /** What the source is and what it holds, or null when it has not been described. */
  description: string | null
  datasets: DatasetSummary[]
}

/** A source's directory as it is written on the page: its path, or what stands for the connection's directory itself. */
export const directoryText = (directory: string | null) =>
  directory === null || directory === '' ? 'the connection\u2019s own directory' : directory

/**
 * What a new source is to be. Without a connection it reads this database. With a database it
 * reads that database on the server of its connection, and with a directory it is that
 * directory under the directory of its connection, which is then a connection to one.
 */
export interface NewDataSource {
  id: string
  connectionId?: string
  database?: string
  directory?: string
  /** What the source is and what it holds, or null for none. */
  description?: string | null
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

/**
 * A way a column can be read other than as what it is. The ones there are today are of a flat
 * shape that the database keeps as two numbers to a point, which it can also be read as a
 * place on the earth by, and then which of the two numbers is the longitude is said.
 */
export type ColumnReading = 'OnTheEarth' | 'OnTheEarthLatitudeFirst'

/** What a reading makes of a column, in words. */
export const readingText: Record<ColumnReading, string> = {
  OnTheEarth: 'a place on the earth, longitude first',
  OnTheEarthLatitudeFirst: 'a place on the earth, latitude first',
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
  /**
   * The comment the database that holds the relation keeps with the column, as it is now, or
   * null when it has none. It is the source's, and AbcDw never changes it.
   */
  comment: string | null
  /** The other ways a dataset can read the column, each of which makes it a Geography. Empty for most columns. */
  readings: ColumnReading[]
}

export type RelationConstraintKind = 'PrimaryKey' | 'Unique' | 'ForeignKey' | 'Check' | 'Exclusion'

/** A rule the rows of a relation keep, as the database that holds the relation has it. */
export interface RelationConstraint {
  name: string
  kind: RelationConstraintKind
  /** The columns the rule is about, in the order the constraint has them. For a check, the columns its condition names. */
  columns: string[]
  /** The relation the rows of a foreign key refer to, or null for every other kind. */
  referencedRelation: RelationName | null
  /** The columns of that relation that `columns` match, one for each. Empty for every other kind. */
  referencedColumns: string[]
  /** The whole rule in the SQL of the database that holds the relation. */
  definition: string
  /** Whether that database vouches that every row keeps the rule. */
  isValidated: boolean
}

/** An index of a relation, as the database that holds the relation has it. */
export interface RelationIndex {
  name: string
  /** How the index is built, in that database's own word, such as `btree` or `nonclustered`. */
  method: string
  isUnique: boolean
  /** What the index is ordered by, most significant first: a column, or an expression. */
  keyColumns: { expression: string; isDescending: boolean }[]
  /** The columns kept in the index without being part of its order. */
  includedColumns: string[]
  /** The condition a row meets to be in the index, or null when every row is in it. */
  filter: string | null
  /** The name of the constraint the index is there to enforce, or null when it enforces none. */
  constraint: string | null
}

export interface RegisterDatasetRequest {
  id: string
  backingRelation: RelationName
  /** The names of the columns of the relation that the dataset is to have, in order. Each keeps its name. */
  columns: string[]
  /** What the dataset holds and what it is for, or null for none. */
  description?: string | null
  /** How the dataset reads each column that it does not read as what it is, by the column's name. */
  readings?: Record<string, ColumnReading>
}

export interface DatasetColumn {
  /** The column's name, which is the one it has in the relation that supplies the rows. */
  name: string
  /** The kind of value that was registered for the column. */
  dataKind: DataKind
  isNullable: boolean
  maxLength: number | null
  precision: number | null
  scale: number | null
  /** The comment users gave the column, as it is now, or null when it has none. */
  comment: string | null
  /**
   * The comment the source keeps with the column, as it is now, or null when it has none or
   * could not be read. It is the source's, and AbcDw never changes it.
   */
  sourceComment: string | null
  /** How the dataset reads the column, when that is not as what the relation keeps it as, or null. */
  reading: ColumnReading | null
}

export interface Dataset {
  sourceId: string
  id: string
  relation: RelationName
  backingRelation: RelationName
  /** What the dataset holds and what it is for, in the users' words, or null when it has not been described. */
  description: string | null
  /**
   * The comment the source keeps with the relation behind the dataset, as it is now, or null
   * when it has none or could not be read. It is the source's, and AbcDw never changes it.
   */
  sourceComment: string | null
  columns: DatasetColumn[]
  /**
   * The columns of the relation that supplies the rows that the dataset does not have, as they
   * are now and in the relation's order: those left out when it was registered, those that
   * cannot be part of a dataset, and those added since. Null when the relation could not be
   * read, or is gone.
   */
  otherColumns: RelationColumn[] | null
  /** What no longer agrees between the registration and the database, in words. Empty when everything agrees. */
  problems: string[]
  /**
   * Why the SQL of a transformation or a validation cannot read the dataset, in words, or null
   * when it can. Such SQL runs as the role `abcdw_engineer`, and a dataset can agree with the
   * database and be looked at here while that role is refused what it reads.
   */
  readRefusal: string | null
}

/** A column of a dataset, as a diagram of its source shows it. */
export interface DiagramColumn {
  name: string
  dataKind: DataKind
  isNullable: boolean
}

/** A dataset in the diagram of its source: the relation behind it, whose keys are its keys, and its columns. */
export interface DiagramDataset {
  id: string
  backingRelation: RelationName
  columns: DiagramColumn[]
}

/** The primary key, when there is one, and the foreign keys of a relation, in order of their names. */
export interface RelationKeys {
  relation: RelationName
  keys: RelationConstraint[]
}

/**
 * What a diagram of a source is drawn from, as the database has it now: the datasets, the keys
 * of the relations behind them and of those they refer to, and the relations they refer to
 * that no dataset of the source reads, with their columns, or null when those could not be read.
 * When the keys could not be read, `keys` is empty and `keysError` says why.
 */
export interface DataSourceDiagram {
  datasets: DiagramDataset[]
  keys: RelationKeys[]
  otherRelations: { relation: RelationName; columns: RelationColumn[] | null }[]
  keysError: string | null
}

/** A revision of the comment users gave a column of a dataset. */
export interface DatasetColumnComment {
  column: string
  /** Which revision of the column's comment it is, from 1. */
  revision: number
  /** What the comment said from then on, or null when this revision took it away. */
  text: string | null
  changedAt: string
  changedBy: string | null
  /** Why the revision was made, when whoever made it said so. */
  comment: string | null
}

/** A revision of the description of a data source or of a dataset. */
export interface DescriptionRevision {
  /** Which revision of the description it is, from 1. */
  revision: number
  /** What the description said from then on, or null when this revision took it away. */
  description: string | null
  changedAt: string
  changedBy: string | null
  /** Why the revision was made, when whoever made it said so. */
  comment: string | null
}

/**
 * Which page of rows to read, in which order, and which rows are wanted, as for the rows of a
 * reference. Without a sort they come in the order of the first column. The rows of a table
 * that is not registered cannot be filtered, and for those the filters are left empty.
 */
export type RowsPageRequest = RowsRequest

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
  descriptions: (id: string) => ['data-sources', id, 'descriptions'] as const,
  state: (id: string) => ['data-sources', id, 'state'] as const,
  diagram: (id: string) => ['data-sources', id, 'diagram'] as const,
  relations: (id: string) => ['data-sources', id, 'relations'] as const,
  relationColumns: (id: string, relation: RelationName) =>
    ['data-sources', id, 'relations', relation.schema, relation.name] as const,
  relationConstraints: (id: string, relation: RelationName) =>
    ['data-sources', id, 'relations', relation.schema, relation.name, 'constraints'] as const,
  relationIndexes: (id: string, relation: RelationName) =>
    ['data-sources', id, 'relations', relation.schema, relation.name, 'indexes'] as const,
  dataset: (id: string, datasetId: string) => ['data-sources', id, 'datasets', datasetId] as const,
  // Under the dataset's own key, so that a change to a comment makes both stale in one go.
  datasetColumnComments: (id: string, datasetId: string) =>
    ['data-sources', id, 'datasets', datasetId, 'column-comments'] as const,
  datasetDescriptions: (id: string, datasetId: string) =>
    ['data-sources', id, 'datasets', datasetId, 'descriptions'] as const,
  // Not under the dataset's own key: the rows are read apart from what was registered.
  datasetRows: (id: string, datasetId: string, request: RowsPageRequest) =>
    ['data-sources', id, 'dataset-rows', datasetId, request] as const,
  relationRows: (id: string, relation: RelationName, request: RowsPageRequest) =>
    ['data-sources', id, 'relation-rows', relation.schema, relation.name, request] as const,
}

const pathOf = (id: string) => `/data-sources/${encodeURIComponent(id)}`

const datasetPathOf = (id: string, datasetId: string) => `${pathOf(id)}/datasets/${encodeURIComponent(datasetId)}`

const relationPathOf = (id: string, relation: RelationName) =>
  `${pathOf(id)}/relations/${encodeURIComponent(relation.schema)}/${encodeURIComponent(relation.name)}`

export const listDataSources = () => api.get<DataSourceSummary[]>('/data-sources')

export const getDataSource = (id: string) => api.get<DataSource>(pathOf(id))

export const getDataSourceState = (id: string) => api.get<DataSourceState>(`${pathOf(id)}/state`)

/** What a diagram of the source is drawn from, read where its relations are, as they are now. */
export const getDataSourceDiagram = (id: string) => api.get<DataSourceDiagram>(`${pathOf(id)}/diagram`)

export const createDataSource = (source: NewDataSource) => api.post<DataSource>('/data-sources', source)

/** What giving a source another description would do. Null, or empty text, takes it away. */
export const previewSetSourceDescription = (id: string, description: string | null) =>
  api.put<Preview>(`${pathOf(id)}/description?preview=true`, { description })

/** Gives a source another description, or takes it away, as a new revision kept with why. */
export const setSourceDescription = (id: string, description: string | null, why = '') =>
  api.put<void>(`${pathOf(id)}/description`, { description, comment: why.trim() === '' ? undefined : why })

/** Every revision of the description of a source, the latest first. */
export const getSourceDescriptions = (id: string) => api.get<DescriptionRevision[]>(`${pathOf(id)}/descriptions`)

export const previewDropDataSource = (id: string) => api.delete<Preview>(`${pathOf(id)}?preview=true`)

export const dropDataSource = (id: string) => api.delete<void>(pathOf(id))

/** The relations that can be registered under a data source: those of this database, or of the database it reads. */
export const listRelations = (id: string) => api.get<Relation[]>(`${pathOf(id)}/relations`)

/** The columns of such a relation, with the kind each would have in a dataset. */
export const getRelationColumns = (id: string, relation: RelationName) =>
  api.get<RelationColumn[]>(`${relationPathOf(id, relation)}/columns`)

/**
 * The constraints of a relation a source can read, as the database that holds it has them
 * now. Those behind a dataset are read by the relation that supplies its rows: nothing is
 * recorded of them, and the dataset's view has none of its own.
 */
export const getRelationConstraints = (id: string, relation: RelationName) =>
  api.get<RelationConstraint[]>(`${relationPathOf(id, relation)}/constraints`)

/** The indexes of such a relation, read the same way. */
export const getRelationIndexes = (id: string, relation: RelationName) =>
  api.get<RelationIndex[]>(`${relationPathOf(id, relation)}/indexes`)

export const previewRegisterDataset = (id: string, request: RegisterDatasetRequest) =>
  api.post<Preview>(`${pathOf(id)}/datasets?preview=true`, request)

export const registerDataset = (id: string, request: RegisterDatasetRequest) =>
  api.post<Dataset>(`${pathOf(id)}/datasets`, request)

export const getDataset = (id: string, datasetId: string) => api.get<Dataset>(datasetPathOf(id, datasetId))

/** What giving a dataset another description would do. Null, or empty text, takes it away. */
export const previewSetDatasetDescription = (id: string, datasetId: string, description: string | null) =>
  api.put<Preview>(`${datasetPathOf(id, datasetId)}/description?preview=true`, { description })

/** Gives a dataset another description, or takes it away, as a new revision kept with why. */
export const setDatasetDescription = (id: string, datasetId: string, description: string | null, why = '') =>
  api.put<void>(`${datasetPathOf(id, datasetId)}/description`, {
    description,
    comment: why.trim() === '' ? undefined : why,
  })

/** Every revision of the description of a dataset, the latest first. */
export const getDatasetDescriptions = (id: string, datasetId: string) =>
  api.get<DescriptionRevision[]>(`${datasetPathOf(id, datasetId)}/descriptions`)

const columnCommentPathOf = (id: string, datasetId: string, column: string) =>
  `${datasetPathOf(id, datasetId)}/columns/${encodeURIComponent(column)}/comment`

/** What giving a column of a dataset a comment of the users' own would do. Null, or empty text, takes it away. */
export const previewSetColumnComment = (id: string, datasetId: string, column: string, text: string | null) =>
  api.put<Preview>(`${columnCommentPathOf(id, datasetId, column)}?preview=true`, { text })

/** Gives a column of a dataset a comment of the users' own, or takes it away, as a new revision kept with why. */
export const setColumnComment = (id: string, datasetId: string, column: string, text: string | null, why = '') =>
  api.put<void>(columnCommentPathOf(id, datasetId, column), {
    text,
    comment: why.trim() === '' ? undefined : why,
  })

/** Every revision of the comments users gave the columns of a dataset, the latest first. */
export const getDatasetColumnComments = (id: string, datasetId: string) =>
  api.get<DatasetColumnComment[]>(`${datasetPathOf(id, datasetId)}/column-comments`)

/** A page of the rows a dataset's view returns. */
export const getDatasetRows = (id: string, datasetId: string, request: RowsPageRequest) =>
  api.get<RowSet>(`${datasetPathOf(id, datasetId)}/rows?${rowsQuery(request)}`)

/** A page of the rows of a relation that could be registered, as it is now. Nothing is registered by reading it. */
export const getRelationRows = (id: string, relation: RelationName, request: RowsPageRequest) =>
  api.get<RowSet>(`${relationPathOf(id, relation)}/rows?${rowsQuery(request)}`)

/** What registering several relations at once would do: each under its name in lower case, with every column that can be used. */
export const previewRegisterDatasets = (id: string, relations: RelationName[]) =>
  api.post<Preview>(`${pathOf(id)}/dataset-batches?preview=true`, { relations })

export const registerDatasets = (id: string, relations: RelationName[]) =>
  api.post<DataSource>(`${pathOf(id)}/dataset-batches`, { relations })

export const previewRemoveDataset = (id: string, datasetId: string) =>
  api.delete<Preview>(`${datasetPathOf(id, datasetId)}?preview=true`)

export const removeDataset = (id: string, datasetId: string) => api.delete<void>(datasetPathOf(id, datasetId))
