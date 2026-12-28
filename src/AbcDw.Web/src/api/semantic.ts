import { api } from './client'
import { rowsQuery, type RowsRequest } from './references'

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

/** A field that holds a value, or values in the forms it names, outermost first. */
export interface EntityAttributeField extends Named {
  kind: ValueKind
  forms: ValueForm[]
}

/** A field that leads to one thing of another entity. */
export interface EntityRelationField extends Named {
  /** The ID of the entity it leads to. */
  target: string
}

/** A field that leads to many: the other side of a relation field. */
export interface EntityPopulationField extends Named {
  /** The ID of the population it leads to. */
  target: string
  /** The relation field of that population's entity that leads back. */
  relation: string
}

/** A kind of thing, such as a customer. */
export interface Entity extends Named {
  attributeFields: EntityAttributeField[]
  relationFields: EntityRelationField[]
  populationFields: EntityPopulationField[]
  /** The IDs of the fields that tell one thing from another. */
  keyFields: string[]
  /**
   * What the entity says of all its things together. Left out when it says nothing. When an
   * entity is saved, leaving it out keeps what is kept of it, and stating it puts it in its place.
   */
  universalPopulation?: UniversalPopulation
}

/**
 * What an entity says of its universal population, the population of every one of its things:
 * what they are called together, and the segments and attributes that every population of the
 * entity has too.
 */
export interface UniversalPopulation {
  /** What all the things are called together, such as Sales Orders. */
  name?: string
  description?: string
  segmentFields: PopulationSegmentField[]
  attributeFields: PopulationAttributeField[]
}

/** Something the members of a population are told apart by: a value, or a thing of an entity. */
export interface PopulationSegmentField extends Named {
  kind?: ValueKind
  /** The ID of the entity whose things the members are told apart by, in place of a kind. */
  target?: string
  expression?: string
  /** The values there are, when they are listed. */
  values: string[]
}

/** Something a population says of all its members together. */
export interface PopulationAttributeField extends Named {
  kind: ValueKind
  forms: ValueForm[]
  expression?: string
}

/** Things of an entity that a population says of all its members together. */
export interface PopulationRelationField extends Named {
  target: string
  forms: ValueForm[]
}

/** A set of the things of one entity, such as the open sales orders. */
export interface Population extends Named {
  /** The ID of the entity its members are things of. */
  comprisedOf: string
  /** Which of the entity's things are members. Left out, every one is. */
  condition?: string
  segmentFields: PopulationSegmentField[]
  attributeFields: PopulationAttributeField[]
  relationFields: PopulationRelationField[]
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

/**
 * Where what a population says of its members is read: a dataset that holds it worked out,
 * one row for each combination of segment values.
 */
export interface PopulationMapping {
  /** The ID of the population. */
  population: string
  dataset: DatasetName
  /**
   * The segments the dataset is cut by. `all` is what the column holds in a row that is about
   * all members whatever the segment. Left out, the column is empty in such a row.
   */
  segments: { field: string; column: { name: string }; all?: string }[]
  attributes: { field: string; column: { name: string } }[]
}

/** Everything the semantic layer holds. */
export interface SemanticLayer {
  entities: Entity[]
  populations: Population[]
  entityMappings: EntityMapping[]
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

/** A page of the things of an entity, each with the value of its fields, and how many things meet what was asked. */
export interface Things {
  things: Record<string, SemanticValue>[]
  total: number
}

/** A function an expression can apply. */
export interface ExpressionFunction {
  id: string
  does: string
  isOfMany: boolean
}

/** Which history is asked for: that of a definition, or that of its mapping. */
export type HistoryOf = 'entity' | 'population' | 'entityMapping' | 'populationMapping'

export const semanticKeys = {
  layer: ['semantic'] as const,
  functions: ['semantic', 'functions'] as const,
  history: (of: HistoryOf, id: string) => ['semantic', 'history', of, id] as const,
  things: (entity: string, request: RowsRequest) => ['semantic', 'things', entity, request] as const,
  values: (population: string, at: string[]) => ['semantic', 'values', population, ...at] as const,
  segmentValues: (population: string, segment: string) => ['semantic', 'segment-values', population, segment] as const,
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
const populationPath = (id: string) => `/semantic/populations/${encodeURIComponent(id)}`
const why = (comment: string) => (comment.trim() === '' ? undefined : comment.trim())
const whyInAddress = (comment: string) => (comment.trim() === '' ? '' : `?comment=${encodeURIComponent(comment.trim())}`)

/** Registers an entity, or gives the one with its ID another definition. */
export const saveEntity = (definition: Entity, comment: string) =>
  api.put<unknown>(entityPath(definition.id), { definition, comment: why(comment) })

/** Registers a population, or gives the one with its ID another definition. */
export const savePopulation = (definition: Population, comment: string) =>
  api.put<unknown>(populationPath(definition.id), { definition, comment: why(comment) })

export const removeEntity = (id: string, comment: string) => api.delete<void>(entityPath(id) + whyInAddress(comment))

export const removePopulation = (id: string, comment: string) =>
  api.delete<void>(populationPath(id) + whyInAddress(comment))

/** Gives an entity its mapping, or another one. */
export const saveEntityMapping = (definition: EntityMapping, comment: string) =>
  api.put<unknown>(`${entityPath(definition.entity)}/mapping`, { definition, comment: why(comment) })

/** Gives a population its mapping, or another one. */
export const savePopulationMapping = (definition: PopulationMapping, comment: string) =>
  api.put<unknown>(`${populationPath(definition.population)}/mapping`, { definition, comment: why(comment) })

export const removeEntityMapping = (entity: string, comment: string) =>
  api.delete<void>(`${entityPath(entity)}/mapping${whyInAddress(comment)}`)

export const removePopulationMapping = (population: string, comment: string) =>
  api.delete<void>(`${populationPath(population)}/mapping${whyInAddress(comment)}`)

const historyPaths: Record<HistoryOf, (id: string) => string> = {
  entity: (id) => `${entityPath(id)}/history`,
  population: (id) => `${populationPath(id)}/history`,
  entityMapping: (id) => `${entityPath(id)}/mapping/history`,
  populationMapping: (id) => `${populationPath(id)}/mapping/history`,
}

/**
 * What was done to a definition or to its mapping, the latest first. Something that never was,
 * such as the mapping of an entity that was never mapped, has no history and is refused as not found.
 */
export const getSemanticHistory = (of: HistoryOf, id: string) =>
  api.get<SemanticRevision[]>(`${historyPaths[of](id)}?expressions=text`)

/**
 * A page of the things of an entity, read through its mapping: those that meet the filters, in
 * the order asked for, or in the order of their key. The request is written as for every other
 * page of rows, with the IDs of fields where those name columns.
 */
export const getThings = (entity: string, request: RowsRequest) =>
  api.get<Things>(`${entityPath(entity)}/things?${rowsQuery(request)}`)

/**
 * What a population says of its members at the segment values given, each written
 * `segment:value`. A segment that is left out stands for all members.
 */
export const getPopulationValues = (population: string, at: string[]) =>
  api.get<Record<string, SemanticValue>>(
    `${populationPath(population)}/values${at.length === 0 ? '' : `?${at.map((pair) => `at=${encodeURIComponent(pair)}`).join('&')}`}`,
  )

/** The values a segment has in the data of a population. */
export const getSegmentValues = (population: string, segment: string) =>
  api.get<{ values: SemanticValue[]; total: number }>(
    `${populationPath(population)}/segments/${encodeURIComponent(segment)}/values`,
  )
