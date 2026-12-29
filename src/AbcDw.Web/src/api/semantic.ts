import { api, ApiError } from './client'

// The semantic layer endpoints of the API, with the shapes they take and return. An expression
// is asked for and sent as a line of text, such as `sum(amount)`, never as its tree.

/** The kind of a value. */
export type ValueKind = 'text' | 'integer' | 'number' | 'boolean' | 'date' | 'dateTime' | 'json'

/** How values are held together: in a row, or each under a name. */
export type ValueForm = 'list' | 'map'

/** What every definition and every field of one says of itself. */
interface Named {
  id: string
  /** What it is called. Left out, it goes by its ID. */
  name?: string
  description?: string
}

/**
 * A field that holds a value, or values in the forms it names, outermost first. It has one
 * source: a formula that works it out from other fields, or a column of the entity's dataset.
 */
export interface EntityAttributeField extends Named {
  kind: ValueKind
  forms: ValueForm[]
  /** The formula that works it out for each one, as a line of text. Left out, it is read from a column. */
  expression?: string
}

/** A field that leads to one thing of another entity. */
export interface EntityRelationField extends Named {
  /** The ID of the entity it leads to. */
  target: string
}

/**
 * A field that leads to many things of another entity: the other side of a relation field.
 * It leads to all that lead back, or to those of them its filter lets in, such as the open
 * orders of a customer.
 */
export interface EntityPopulationField extends Named {
  /** The ID of the entity whose things it leads to. */
  target: string
  /** The relation field of that entity that leads back. */
  relation: string
  /** Which of them it leads to, as a formula that is true or false for each. Left out, all of them. */
  filter?: string
}

/** A kind of thing, such as a customer. */
export interface Entity extends Named {
  attributeFields: EntityAttributeField[]
  relationFields: EntityRelationField[]
  populationFields: EntityPopulationField[]
  /** The IDs of the fields that tell one thing from another. */
  keyFields: string[]
  /** The ID of the attribute field that stands for one of them where it is shown, such as the name of a customer. */
  representationField?: string
  /**
   * The IDs of the fields in the order they are shown in, which runs across attribute,
   * relation, and population fields. A field it leaves out comes after those it lists. Left
   * out, attribute fields come first, then relation fields, then population fields.
   */
  fieldOrder?: string[]
  /**
   * What the entity says of all its things together. Left out when it says nothing. When an
   * entity is saved, leaving it out keeps what is kept of it, and stating it puts it in its place.
   */
  universalPopulation?: UniversalPopulation
}

/**
 * What an entity says of all its things together, which is its population: what they are
 * called together, the segments they are told apart by, and the attributes that are worked
 * out over them. Each is worked out over whichever of them are asked: all, those of a row, or
 * those a filter lets in.
 */
export interface UniversalPopulation {
  /** What all the things are called together, such as Sales Orders. */
  name?: string
  description?: string
  segmentFields: PopulationSegmentField[]
  attributeFields: PopulationAttributeField[]
  /** The IDs of the fields in the order they are shown in, across segments and attributes. Left out, segments come first. */
  fieldOrder?: string[]
}

/** Something the things of an entity are told apart by: a value, or a thing of another entity. */
export interface PopulationSegmentField extends Named {
  kind?: ValueKind
  /** The ID of the entity whose things the members are told apart by, in place of a kind. */
  target?: string
  expression?: string
  /** The values there are, when they are listed. */
  values: string[]
}

/** Something that is said of the things of an entity together, such as how many there are. */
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

/** Where the things of an entity are read: the dataset that holds one row for each, and the column of each field. */
export interface EntityMapping {
  /** The ID of the entity. */
  entity: string
  core: {
    dataset: DatasetName
    fields: { field: string; column: { name: string } }[]
  }
}

/** Everything the semantic layer holds. */
export interface SemanticLayer {
  entities: Entity[]
  entityMappings: EntityMapping[]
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

/** Which population a query asks: every thing of an entity, by the ID of the entity. Some of them are asked for with a filter. */
export interface PopulationRef {
  universalOf: string
}

/** A column of a page of a query. */
export interface QueryPageColumn {
  id: string
  /** The kind of its values. For a thing, the kind of the value that tells it apart. */
  kind: ValueKind | null
  nullable: boolean
  /**
   * For a column that holds a thing whose entity names a field to stand for it: the entity,
   * the field, and why it is not read where it is not. The rows then show the key alone.
   */
  representation?: { entity: string; field: string; kind?: ValueKind; notShown?: string }
}

/** A row of a page: what tells it apart, the value of each output, and what stands for each thing among them. */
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
 * A column of the things of an entity as AbcDw lists them by itself: what a page of a query
 * says of a column, and what the list knows of the field it shows.
 */
export interface MemberListColumn extends QueryPageColumn {
  /** Whether it is one of the fields that tell one member from another. */
  key?: boolean
  /** The formula that works the field out, for a field that has one in place of a column. */
  formula?: string
  /**
   * What a condition on the column compares: the field itself, and for a field that leads to
   * another entity the field that stands for the thing, or the one that tells it apart. Left
   * out where there is neither, and the column is then not narrowed by a value.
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

/** A page of the things of an entity as AbcDw lists them by itself: the rows, the columns it came to show, and the fields it left out. */
export interface MemberListPage extends Omit<QueryPage, 'columns'> {
  columns: MemberListColumn[]
  leftOut: MemberListLeftOut[]
}

/**
 * What is asked of the things of an entity where AbcDw lists them by itself. Which fields
 * are shown is not said: every field of the entity that can be read is.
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

/** Which history is asked for: that of a definition, or that of its mapping. */
export type HistoryOf = 'entity' | 'entityMapping'

export const semanticKeys = {
  layer: ['semantic'] as const,
  functions: ['semantic', 'functions'] as const,
  history: (of: HistoryOf, id: string) => ['semantic', 'history', of, id] as const,
  members: (asked: MemberListRequest, offset: number, limit: number) => ['semantic', 'members', asked, offset, limit] as const,
  said: (source: PopulationRef, query: unknown) => ['semantic', 'said', source, query] as const,
  choices: (source: PopulationRef, segment: string) => ['semantic', 'choices', source, segment] as const,
}

/** What something goes by: its name, or its ID when it has none. */
export const labelOf = (named: { id: string; name?: string }) => named.name ?? named.id

/**
 * What all the things of an entity go by together, such as Sales Orders: the name of its
 * universal population, or what one of them goes by while it has none. It is what the entity
 * is headed by, and `labelOf` what one of its things is called.
 */
export const allLabelOf = (entity: Entity) => entity.universalPopulation?.name ?? labelOf(entity)

export const getSemanticLayer = () => api.get<SemanticLayer>('/semantic?expressions=text')

export const listExpressionFunctions = () => api.get<ExpressionFunction[]>('/semantic/functions')

const entityPath = (id: string) => `/semantic/entities/${encodeURIComponent(id)}`
const why = (comment: string) => (comment.trim() === '' ? undefined : comment.trim())
const whyInAddress = (comment: string) => (comment.trim() === '' ? '' : `?comment=${encodeURIComponent(comment.trim())}`)

/**
 * Registers an entity, or gives the one with its ID another definition, together with where
 * it is read from, as one change: its mapping, or null when it is read from no dataset, which
 * takes a mapping it has away. The two are kept apart, each with its history.
 */
export const saveEntity = (definition: Entity, mapping: EntityMapping | null, comment: string) =>
  api.put<unknown>(entityPath(definition.id), { definition, mapping, comment: why(comment) })

/** Removes an entity, and with it where it is read from. */
export const removeEntity = (id: string, comment: string) =>
  api.delete<void>(`${entityPath(id)}?withMapping=true${whyInAddress(comment).replace('?', '&')}`)

const historyPaths: Record<HistoryOf, (id: string) => string> = {
  entity: (id) => `${entityPath(id)}/history`,
  entityMapping: (id) => `${entityPath(id)}/mapping/history`,
}

/**
 * What was done to a definition or to its mapping, the latest first. Something that never was,
 * such as the mapping of an entity that was never mapped, has no history and is refused as not found.
 */
export const getSemanticHistory = (of: HistoryOf, id: string) =>
  api.get<SemanticRevision[]>(`${historyPaths[of](id)}?expressions=text`)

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
 * A page of the things of an entity as AbcDw lists them by itself, with how many there are
 * in all. The server writes the query from the definition and reads it in the same
 * request: every field of the entity that can be read is a column, and one that cannot is
 * named with why, so the list is asked for once.
 */
export const askMembersPage = (asked: MemberListRequest, offset: number, limit: number) =>
  api.post<MemberListPage>('/semantic/members/pages', { ...asked, offset, limit, total: true })

/**
 * Whether an error says that a row a page was asked under is no row of its node: no member
 * has the values that were chosen together. It is how the data stands, and no fault.
 */
export const isNoSuchRow = (error: unknown) => error instanceof ApiError && error.code === 'PathNotFound'
