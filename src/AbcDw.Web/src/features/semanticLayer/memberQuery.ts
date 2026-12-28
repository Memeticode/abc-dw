import type { Filter, Sort } from '../../api/references'
import type { Entity, PopulationRef, SemanticLayer, ValueKind } from '../../api/semantic'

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
  /**
   * The way to what a filter compares: the field itself, and for a field that leads to
   * another entity the field that stands for the thing, or the one that tells it apart.
   * Nothing where there is neither, and the column is then not filtered by a value.
   */
  compared?: { path: string; kind: ValueKind }
}

/**
 * The columns of the members of an entity: every field its dataset holds a column for that a
 * query can read, in the order its mapping has them. A field that a formula works out, one
 * that holds a list or a map, and one that holds JSON are left out: a query does not read
 * those yet.
 */
export function columnsOf(entity: Entity, layer: SemanticLayer): MemberColumn[] {
  const mapping = layer.entityMappings.find((each) => each.entity === entity.id)
  const keys = new Set(entity.keyFields)
  const columns: MemberColumn[] = []
  for (const { field } of mapping?.core.fields ?? []) {
    const attribute = entity.attributeFields.find((each) => each.id === field)
    if (attribute !== undefined) {
      if (attribute.forms.length === 0 && attribute.kind !== 'json' && attribute.expression === undefined) {
        columns.push({ id: field, isKey: keys.has(field), kind: attribute.kind, compared: { path: field, kind: attribute.kind } })
      }

      continue
    }

    const relation = entity.relationFields.find((each) => each.id === field)
    const target = layer.entities.find((each) => each.id === relation?.target)
    if (target === undefined) continue

    // What tells the thing apart, and what stands for it, when its entity names a field for that and reads it.
    const read = new Set(layer.entityMappings.find((each) => each.entity === target.id)?.core.fields.map((each) => each.field))
    const plain = (id: string | undefined) =>
      target.attributeFields.find(
        (each) => each.id === id && each.forms.length === 0 && each.kind !== 'json' && each.expression === undefined && read.has(each.id),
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

/**
 * The query that asks for the members of a population: a row for each, with the columns
 * given, narrowed by the filters and in the order chosen. Left to itself, the order is that
 * of the key, which the query engine adds to whatever order is asked.
 */
export function memberQuery(source: PopulationRef, columns: MemberColumn[], filters: Filter[], sort: Sort | null) {
  const conditions = filters.flatMap((filter) => {
    const column = columns.find((each) => each.id === filter.column)
    const condition = column === undefined ? null : conditionOf(filter, column)
    return condition === null ? [] : [condition]
  })
  return {
    root: {
      id: 'members',
      kind: 'members',
      source,
      fields: columns.map((column) => ({ id: column.id, path: column.id })),
      ...(conditions.length === 0 ? {} : { filter: conditions.length === 1 ? conditions[0] : `and(${conditions.join(', ')})` }),
      ...(sort === null ? {} : { sorts: [{ output: sort.column, direction: sort.descending ? 'descending' : 'ascending' }] }),
    },
  }
}
