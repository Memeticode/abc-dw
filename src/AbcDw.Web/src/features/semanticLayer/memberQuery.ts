import { ApiError } from '../../api/client'
import type { Filter, Sort } from '../../api/references'
import type { AskedQuery, Entity, PopulationRef, SemanticLayer, SemanticValue, ValueKind } from '../../api/semantic'
import { entityFieldsOf } from './fieldOrder'

// The members of a population as a query of the semantic layer: which fields of their entity
// a row shows, and how the filters and the order a person chose are said in it. The page of
// an entity asks it of all its things, and the page of a population of its members.

/** A column of the members: a field of their entity, as the query asks for it. */
export interface MemberColumn {
  /** The ID of the field, which is also the ID of the output. */
  id: string
  isKey: boolean
  /** The kind of what a row shows there: the field's own, or that of what stands for the thing it leads to. */
  kind: ValueKind
  /** For a field that leads to another entity, that entity. */
  leadsTo?: Entity
  /** For a field that a formula works out, the formula as it is written. Such a field has no column of its own. */
  formula?: string
  /**
   * The way to what a filter compares: the field itself, and for a field that leads to
   * another entity the field that stands for the thing, or the one that tells it apart.
   * Nothing where there is neither, and the column is then not filtered by a value.
   */
  compared?: { path: string; kind: ValueKind }
}

/**
 * The columns of the members of an entity: every field its dataset holds a column for, and
 * every field a formula works out, in the order the entity names for its fields. A field that
 * holds a list or a map and one that holds JSON are left out: a query does not read those yet.
 *
 * A field a formula works out is asked for as any other. Whether its formula is one the data
 * can be asked for is the server's to say, and `notReadOf` reads its answer.
 */
export function columnsOf(entity: Entity, layer: SemanticLayer): MemberColumn[] {
  const mapping = layer.entityMappings.find((each) => each.entity === entity.id)
  const keys = new Set(entity.keyFields)
  const read = new Set(mapping?.core.fields.map((each) => each.field))
  const columns: MemberColumn[] = []
  for (const each of entityFieldsOf(entity)) {
    const field = each.id
    if (each.type === 'population') continue
    if (each.type === 'attribute') {
      if ((read.has(field) || each.expression !== undefined) && each.forms.length === 0 && each.kind !== 'json') {
        columns.push({
          id: field,
          isKey: keys.has(field),
          kind: each.kind,
          compared: { path: field, kind: each.kind },
          ...(each.expression === undefined ? {} : { formula: each.expression }),
        })
      }

      continue
    }

    if (!read.has(field)) continue
    const target = layer.entities.find((other) => other.id === each.target)
    if (target === undefined) continue

    // What tells the thing apart, and what stands for it, when its entity names a field for that and reads it.
    const readThere = new Set(layer.entityMappings.find((other) => other.entity === target.id)?.core.fields.map((other) => other.field))
    const plain = (id: string | undefined) =>
      target.attributeFields.find(
        (other) => other.id === id && other.forms.length === 0 && other.kind !== 'json' && other.expression === undefined && readThere.has(other.id),
      )
    const key = target.keyFields.length === 1 ? plain(target.keyFields[0]) : undefined
    const shown = plain(target.representationField)
    const by = shown ?? key
    columns.push({
      id: field,
      isKey: keys.has(field),
      kind: by?.kind ?? 'text',
      leadsTo: target,
      compared: by === undefined ? undefined : { path: `${field}.${by.id}`, kind: by.kind },
    })
  }

  return columns
}

/**
 * The fields a formula works out that a page of members was refused for, each with why, when
 * they are all that stands between the query and the data: the server names every field it
 * cannot read by where the query asks for it. Nothing when the page was refused for anything
 * else, which is then told as it is.
 *
 * @param columns The columns that were asked for, in the order the query listed them.
 */
export function notReadOf(error: unknown, columns: MemberColumn[]): Record<string, string> | null {
  const told = error instanceof ApiError && error.code === 'NotBound' ? error.problem?.diagnostics : undefined
  if (!Array.isArray(told) || told.length === 0) return null

  const fields: Record<string, string> = {}
  for (const each of told) {
    // Where a field is asked for is written $.root.fields[2].path, or further down when the members hang under a row.
    const at = each?.node === 'members' && typeof each.path === 'string' ? /\.fields\[(\d+)\]\.path$/.exec(each.path) : null
    const column = at === null ? undefined : columns[Number(at[1])]
    if (column?.formula === undefined || typeof each.message !== 'string') return null
    fields[column.id] ??= each.message
  }

  return fields
}

/** A text as a formula states it: between double quotes, with a quote and a backslash in it marked. */
const quoted = (text: string) => `"${text.replace(/\\/g, '\\\\').replace(/"/g, '\\"')}"`

/**
 * A value as a formula states it for a kind. What does not read as the kind is stated as
 * text, so that the server says in its own words that the two do not go together.
 */
function stated(kind: ValueKind, value: string): string {
  const text = value.trim()
  const reads =
    kind === 'integer' ? /^-?\d+$/.test(text)
    : kind === 'number' ? /^-?\d+(\.\d+)?$/.test(text)
    : kind === 'boolean' ? text === 'true' || text === 'false'
    : kind === 'date' ? /^\d{4}-\d{2}-\d{2}$/.test(text)
    : kind === 'dateTime' ? /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}$/.test(text)
    : false
  return reads ? text : quoted(kind === 'text' ? value : text)
}

/** One filter as a condition of a formula, or nothing where its column cannot be compared with a value. */
function conditionOf(filter: Filter, column: MemberColumn): string | null {
  // Whether there is something at all is asked of the field itself: of the thing, for one that leads to another entity.
  if (filter.operator === 'IsNull') return `is-empty(${column.id})`
  if (filter.operator === 'IsNotNull') return `not(is-empty(${column.id}))`
  if (column.compared === undefined) return null

  const { path, kind } = column.compared
  const value = stated(kind, filter.value)
  switch (filter.operator) {
    case 'Equal':
      return `equals(${path}, ${value})`
    case 'NotEqual':
      // What has nothing there is not the value either.
      return `or(not-equals(${path}, ${value}), is-empty(${path}))`
    case 'LessThan':
      return `less-than(${path}, ${value})`
    case 'LessThanOrEqual':
      return `less-than-or-equals(${path}, ${value})`
    case 'GreaterThan':
      return `greater-than(${path}, ${value})`
    case 'GreaterThanOrEqual':
      return `greater-than-or-equals(${path}, ${value})`
    case 'Contains':
      return `contains(${path}, ${quoted(filter.value)})`
    case 'StartsWith':
      return `starts-with(${path}, ${quoted(filter.value)})`
    default:
      return null
  }
}

/** The filters a person set as one condition of a formula, which a member meets or does not. Nothing where none is set. */
export function filterOf(columns: MemberColumn[], filters: Filter[]): string | undefined {
  const conditions = filters.flatMap((filter) => {
    const column = columns.find((each) => each.id === filter.column)
    const condition = column === undefined ? null : conditionOf(filter, column)
    return condition === null ? [] : [condition]
  })
  return conditions.length === 0 ? undefined : conditions.length === 1 ? conditions[0] : `and(${conditions.join(', ')})`
}

/**
 * The node that asks for the members of a population: a row for each, with the columns
 * given, narrowed by the filters and in the order chosen. Left to itself, the order is that
 * of the key, which the query engine adds to whatever order is asked.
 */
export function memberNode(source: PopulationRef, columns: MemberColumn[], filters: Filter[], sort: Sort | null) {
  const filter = filterOf(columns, filters)
  return {
    id: 'members',
    kind: 'members',
    source,
    fields: columns.map((column) => ({ id: column.id, path: column.id })),
    ...(filter === undefined ? {} : { filter }),
    ...(sort === null ? {} : { sorts: [{ output: sort.column, direction: sort.descending ? 'descending' : 'ascending' }] }),
  }
}

/**
 * The node that asks what a population says of its members together: one row, with the
 * value of each attribute given, worked out over the members that meet the filters, or over
 * all of them when none is set.
 */
export function saidNode(source: PopulationRef, attributes: string[], filter: string | undefined) {
  return {
    id: 'said',
    kind: 'aggregate',
    source,
    attributes: attributes.map((id) => ({ id, attribute: id })),
    ...(filter === undefined ? {} : { filter }),
  }
}

/** A value of a segment that was chosen: the segment, and the value as the page that listed it gave it. */
export interface PickedSegment {
  segment: string
  value: SemanticValue
}

/**
 * A node as it is asked of a population, of all its members or of those that have the
 * values of segments that were chosen.
 *
 * With nothing chosen, the node is the query. With values chosen, the node hangs under one
 * that tells the members of the population apart by those segments, and is read under the row
 * of the values chosen, as a report reads the rows a row opens into. So a segment that ranks,
 * ranks among the members of the population: what the node itself filters narrows the
 * members of that row, and moves no rank. Where no member has the values chosen together,
 * there is no such row, and the page says so.
 */
export function under(source: PopulationRef, picked: PickedSegment[], node: { id: string }): AskedQuery {
  if (picked.length === 0) {
    return { query: { root: node } }
  }

  return {
    query: {
      root: {
        id: 'chosen',
        kind: 'aggregate',
        source,
        segments: picked.map((each) => ({ id: each.segment, segment: each.segment })),
        children: [{ scope: 'parentMembers', node }],
      },
    },
    node: node.id,
    ancestors: [{ node: 'chosen', identity: Object.fromEntries(picked.map((each) => [each.segment, each.value])) }],
  }
}

/** The query that asks for the values a segment has among the members of a population, each once, in their order. */
export function segmentValuesQuery(source: PopulationRef, segment: string): AskedQuery {
  return { query: { root: { id: 'values', kind: 'aggregate', source, segments: [{ id: 'value', segment }] } } }
}
