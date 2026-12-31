import { api, ApiError } from './client'

// The semantic layer endpoints of the API, with the shapes they take and return. An expression
// is asked for and sent as a line of text, such as `members().sum(amount)`, never as its tree.

/** The kind of a value. */
export type ValueKind = 'text' | 'integer' | 'number' | 'boolean' | 'date' | 'dateTime' | 'json'

/** How values are held together: in a row, or each under a name. */
export type ValueForm = 'list' | 'map'

/** What every field of a definition says of itself. */
interface Named {
  id: string
  /** What it is called. Left out, it goes by its ID. */
  name?: string
  description?: string
}

/**
 * A field that holds a value, or values in the forms it names, outermost first. It has one
 * source: a formula that works it out from other fields, or a column of the population's dataset.
 */
export interface EntityAttributeField extends Named {
  kind: ValueKind
  forms: ValueForm[]
  /** The formula that works it out for each one, as a line of text. Left out, it is read from a column. */
  expression?: string
}

/** A field that leads to one entity of a population. */
export interface EntityRelationField extends Named {
  /** The singular ID of the population it leads to one entity of, such as `customer`. */
  target: string
}

/**
 * A field that leads to many entities of a population. It has one source. As the other side
 * of a relation field it leads to all that lead back. Worked out by a formula, it leads to all
 * or some of what another such field leads to, such as `orders.open-orders` or
 * `orders.where(is-open)` for the open orders of a customer.
 */
export interface EntityPopulationField extends Named {
  /** The plural ID of the population whose entities it leads to, such as `sales_orders`. */
  target: string
  /** The relation field of those entities that leads back. Left out where a formula works the field out. */
  relation?: string
  /** The entities it leads to, taken of another field that leads to many, as a line of text. Left out where a relation field leads back. */
  expression?: string
}

/**
 * Things of one kind taken together, such as the customers. One of them is an entity. A
 * population says what is known of each entity, with its entity fields, and what is said of
 * all of them together, with its population fields. When one is saved, its definition is the
 * whole of it: what is left out, it has no longer.
 */
export interface Population {
  /** The ID of one of them, such as `sales_order`: what a field that leads to one of them names. */
  singularId: string
  /** The ID of all of them, such as `sales_orders`: what the population is addressed by, and what a query and a field that leads to many name. */
  pluralId: string
  /** What one of them is called, such as Sales Order. Left out, it goes by the singular ID. */
  singularName?: string
  /** What all of them are called together, such as Sales Orders. Left out, they go by the plural ID. */
  pluralName?: string
  description?: string
  /** The IDs of the entity fields that tell one entity from another. */
  keyFields: string[]
  /** The ID of the attribute field that stands for one of them where it is shown, such as the name of a customer. */
  representationField?: string
  entityAttributeFields: EntityAttributeField[]
  entityRelationFields: EntityRelationField[]
  entityPopulationFields: EntityPopulationField[]
  /**
   * The IDs of the entity fields in the order they are shown in, which runs across attribute,
   * relation, and population fields. A field it leaves out comes after those it lists. Left
   * out, attribute fields come first, then relation fields, then population fields.
   */
  entityFieldOrder?: string[]
  /**
   * What is said of all of them together: the segments they are told apart by, the subsets
   * that hold some of them, and the attributes that are worked out over them. Each is worked
   * out over whichever of them are asked: all, those of a row, or those a filter lets in.
   */
  populationSegmentFields: PopulationSegmentField[]
  /** Some of them, each said once. Left out where there is none. */
  populationSubsetFields?: PopulationSubsetField[]
  populationAttributeFields: PopulationAttributeField[]
  /** The IDs of the population fields in the order they are shown in, across segments, subsets, and attributes. Left out, segments come first. */
  populationFieldOrder?: string[]
}

/** Some of the entities of a population, said once and taken of whichever of them are asked: the open orders among the orders. */
export interface PopulationSubsetField extends Named {
  /** The plural ID of the population whose entities it holds, which is the one that declares it. */
  target: string
  /** Which of the members at hand it holds, as a line of text, such as `members().where(is-open)`. */
  expression: string
}

/** Something the entities of a population are told apart by: a value, or an entity of a population. */
export interface PopulationSegmentField extends Named {
  kind?: ValueKind
  /** The singular ID of the population whose entities the members are told apart by, in place of a kind. */
  target?: string
  expression?: string
  /** The values there are, when they are listed. */
  values: string[]
}

/** Something that is said of the entities of a population together, such as how many there are. */
export interface PopulationAttributeField extends Named {
  kind: ValueKind
  forms: ValueForm[]
  expression?: string
}

/** A table or view of the database, by its schema and its name. */
export interface DatasetName {
  schema: string
  name: string
}

/** Where the entities of a population are read: the dataset that holds one row for each, and the column of each field. */
export interface PopulationMapping {
  /** The plural ID of the population. */
  population: string
  core: {
    dataset: DatasetName
    fields: { field: string; column: { name: string } }[]
  }
}

/** Everything the semantic layer holds. */
export interface SemanticLayer {
  populations: Population[]
  populationMappings: PopulationMapping[]
}

/** One entry of the history of a definition or a mapping: what was done, and what it said from then on. */
export interface SemanticRevision {
  revision: number
  change: 'Registered' | 'Changed' | 'Removed'
  /** What it said after the change, as it is written. Null for the entry that removed it. */
  definition: unknown
  changedAt: string
  changedBy: string | null
  comment: string | null
}

/** A value as the data holds it. A whole number and a number with a fraction come as text, so that none of it is lost. */
export type SemanticValue = string | number | boolean | null

/** Which population a query asks, by its plural ID: every entity of it. Some of them are asked for with a filter. */
export interface PopulationRef {
  population: string
}

/** A column of a page of a query. */
export interface QueryPageColumn {
  id: string
  /** The kind of its values. For an entity, the kind of the value that tells it apart. */
  kind: ValueKind | null
  nullable: boolean
  /**
   * For a column that holds an entity whose population names a field to stand for it: the
   * entity, by its singular ID, the field, and why it is not read where it is not. The rows
   * then show the key alone.
   */
  representation?: { entity: string; field: string; kind?: ValueKind; notShown?: string }
}

/** A row of a page: what tells it apart, the value of each output, and what stands for each entity among them. */
export interface QueryPageRow {
  identity: Record<string, SemanticValue>
  values: Record<string, SemanticValue>
  shown?: Record<string, SemanticValue>
}

/** A page of the answer to a query: the rows of one of its nodes. */
export interface QueryPage {
  node: string
  columns: QueryPageColumn[]
  rows: QueryPageRow[]
  offset: number
  limit: number
  hasMore: boolean
  /** How many rows the node has in all, when that was asked for. Left out for a page past the last row. */
  total?: number
}

/**
 * A column of the entities of a population as AbcDw lists them by itself: what a page of a
 * query says of a column, and what the list knows of the field it shows.
 */
export interface MemberListColumn extends QueryPageColumn {
  /** Whether it is one of the fields that tell one member from another. */
  key?: boolean
  /** The formula that works the field out, for a field that has one in place of a column. */
  formula?: string
  /**
   * What a condition on the column compares: the field itself, and for a field that leads to
   * an entity the field that stands for that one, or the one that tells it apart. Left out
   * where there is neither, and the column is then not narrowed by a value.
   */
  comparedBy?: { path: string; kind: ValueKind }
}

/** A field the list of the members leaves out because the data cannot be asked for it, with why. */
export interface MemberListLeftOut {
  field: string
  code: string
  message: string
  /** The table and the column it is about, which only those who may know where data is kept are told. */
  physical?: string
}

/** A page of the entities of a population as AbcDw lists them by itself: the rows, the columns it came to show, and the fields it left out. */
export interface MemberListPage extends Omit<QueryPage, 'columns'> {
  columns: MemberListColumn[]
  leftOut: MemberListLeftOut[]
}

/**
 * What is asked of the entities of a population where AbcDw lists them by itself. Which
 * fields are shown is not said: every field of an entity that can be read is.
 */
export interface MemberListRequest {
  source: PopulationRef
  /** The condition a member meets to be listed, as a formula. Left out for all of them. */
  filter?: string
  /** What the rows are ordered by: a column, by its ID, and which way. Left to itself, the order is that of the key. */
  sorts?: { output: string; direction: 'ascending' | 'descending' }[]
  /** The value of each segment the members listed have, by the ID of the segment, as a page gave it. */
  chosen?: Record<string, SemanticValue>
}

/** A row of a page as another page is asked under it: its node, and what tells it apart, as the page that held it gave it. */
export interface QueryRowKey {
  node: string
  identity: Record<string, SemanticValue>
}

/**
 * What is asked of the data: a query, and where it is not the root that is read, the node
 * that is, with the rows above it that it is read under, from the root down.
 */
export interface AskedQuery {
  query: unknown
  node?: string
  ancestors?: QueryRowKey[]
}

/** A function an expression can apply. */
export interface ExpressionFunction {
  id: string
  does: string
  isOfMany: boolean
}

/** Something an expression can do with many entities, written after them with a dot, as in `members().count()`. */
export interface ExpressionOperation {
  id: string
  /** How it is written, with a word for what stands between its brackets: `where(condition)`, `count()`. */
  written: string
  does: string
}

/** Which history is asked for: that of a definition, or that of its mapping. */
export type HistoryOf = 'population' | 'populationMapping'

export const semanticKeys = {
  layer: ['semantic'] as const,
  functions: ['semantic', 'functions'] as const,
  operations: ['semantic', 'operations'] as const,
  history: (of: HistoryOf, id: string) => ['semantic', 'history', of, id] as const,
  members: (asked: MemberListRequest, offset: number, limit: number) => ['semantic', 'members', asked, offset, limit] as const,
  said: (source: PopulationRef, query: unknown) => ['semantic', 'said', source, query] as const,
  choices: (source: PopulationRef, segment: string) => ['semantic', 'choices', source, segment] as const,
}

/** What a field goes by: its name, or its ID when it has none. */
export const labelOf = (named: { id: string; name?: string }) => named.name ?? named.id

/** What one entity of a population goes by, such as Sales Order: its singular name, or its singular ID when it has none. */
export const singularLabelOf = (population: Pick<Population, 'singularId' | 'singularName'>) =>
  population.singularName ?? population.singularId

/**
 * What all the entities of a population go by together, such as Sales Orders: its plural
 * name, or its plural ID when it has none. It is what the population is headed by.
 */
export const pluralLabelOf = (population: Pick<Population, 'pluralId' | 'pluralName'>) => population.pluralName ?? population.pluralId

export const getSemanticLayer = () => api.get<SemanticLayer>('/semantic?expressions=text')

export const listExpressionFunctions = () => api.get<ExpressionFunction[]>('/semantic/functions')

export const listExpressionOperations = () => api.get<ExpressionOperation[]>('/semantic/operations')

const populationPath = (pluralId: string) => `/semantic/populations/${encodeURIComponent(pluralId)}`
const why = (comment: string) => (comment.trim() === '' ? undefined : comment.trim())
const whyInAddress = (comment: string) => (comment.trim() === '' ? '' : `?comment=${encodeURIComponent(comment.trim())}`)

/**
 * Registers a population, or gives the one with its plural ID another definition, together
 * with where it is read from, as one change: its mapping, or null when it is read from no
 * dataset, which takes a mapping it has away. The definition is the whole of it: what it
 * leaves out, the population has no longer. The two are kept apart, each with its history.
 */
export const savePopulation = (definition: Population, mapping: PopulationMapping | null, comment: string) =>
  api.put<unknown>(populationPath(definition.pluralId), { definition, mapping, comment: why(comment) })

/** Removes a population, by its plural ID, and with it where it is read from. */
export const removePopulation = (pluralId: string, comment: string) =>
  api.delete<void>(`${populationPath(pluralId)}?withMapping=true${whyInAddress(comment).replace('?', '&')}`)

const historyPaths: Record<HistoryOf, (pluralId: string) => string> = {
  population: (pluralId) => `${populationPath(pluralId)}/history`,
  populationMapping: (pluralId) => `${populationPath(pluralId)}/mapping/history`,
}

/**
 * What was done to a definition or to its mapping, the latest first, by the plural ID of the
 * population. Something that never was, such as the mapping of a population that was never
 * mapped, has no history and is refused as not found.
 */
export const getSemanticHistory = (of: HistoryOf, pluralId: string) =>
  api.get<SemanticRevision[]>(`${historyPaths[of](pluralId)}?expressions=text`)

/**
 * A page of the answer to a query, read from the data as whoever asks may see it. The query
 * travels with the request, with the node that is read and the rows it is read under where
 * that is not the root.
 *
 * @param total Whether the page also says how many rows there are in all, which a list that is paged shows.
 */
export const askQueryPage = (asked: AskedQuery, offset: number, limit: number, total = true) =>
  api.post<QueryPage>('/semantic/queries/pages', { ...asked, offset, limit, total })

/**
 * A page of the entities of a population as AbcDw lists them by itself, with how many there
 * are in all. The server writes the query from the definition and reads it in the same
 * request: every field of an entity that can be read is a column, and one that cannot is
 * named with why, so the list is asked for once.
 */
export const askMembersPage = (asked: MemberListRequest, offset: number, limit: number) =>
  api.post<MemberListPage>('/semantic/members/pages', { ...asked, offset, limit, total: true })

/**
 * Whether an error says that a row a page was asked under is no row of its node: no member
 * has the values that were chosen together. It is how the data stands, and no fault.
 */
export const isNoSuchRow = (error: unknown) => error instanceof ApiError && error.code === 'PathNotFound'
