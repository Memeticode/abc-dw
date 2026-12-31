import type { Filter, Sort } from '../../api/references'
import type { AskedQuery, MemberListColumn, MemberListRequest, PopulationRef, SemanticValue, ValueKind } from '../../api/semantic'

// What a person chose on the page of the entities of a population, as it is asked of the
// semantic layer. The entities themselves are listed by the server, which writes their query
// from the definition: here are the filters, the order, and the values of segments a person
// set, as that list and the queries beside it take them.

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
function conditionOf(filter: Filter, column: MemberListColumn): string | null {
  // Whether there is something at all is asked of the field itself: of the entity, for one that leads to another entity.
  if (filter.operator === 'IsNull') return `is-empty(${column.id})`
  if (filter.operator === 'IsNotNull') return `not(is-empty(${column.id}))`
  if (column.comparedBy === undefined) return null

  const { path, kind } = column.comparedBy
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
 * The filters a person set as one condition of a formula, which a member meets or does not.
 * Nothing where none is set. What each column compares is what the list of the members said
 * of it, so a filter on a column the list no longer has says nothing.
 */
export function filterOf(columns: MemberListColumn[], filters: Filter[]): string | undefined {
  const conditions = filters.flatMap((filter) => {
    const column = columns.find((each) => each.id === filter.column)
    const condition = column === undefined ? null : conditionOf(filter, column)
    return condition === null ? [] : [condition]
  })
  return conditions.length === 0 ? undefined : conditions.length === 1 ? conditions[0] : `and(${conditions.join(', ')})`
}

/**
 * What is asked of the list of the entities of a population: all of them or those that meet
 * the filter, in the order chosen, and with the values of segments that were chosen. Left
 * to itself, the order is that of the key, which the query engine adds to whatever order is
 * asked. Which fields a row shows is the server's to say.
 */
export function membersAsked(source: PopulationRef, filter: string | undefined, sort: Sort | null, picked: PickedSegment[]): MemberListRequest {
  return {
    source,
    ...(filter === undefined ? {} : { filter }),
    ...(sort === null ? {} : { sorts: [{ output: sort.column, direction: sort.descending ? ('descending' as const) : ('ascending' as const) }] }),
    ...(picked.length === 0 ? {} : { chosen: Object.fromEntries(picked.map((each) => [each.segment, each.value])) }),
  }
}

/**
 * The node that asks what a population says of its entities together: one row, with the
 * value of each attribute given and how many of them each subset given holds, worked out
 * over those that meet the filters, or over all of them when none is set. An attribute and a
 * subset of a population never share an ID, so each is its own output.
 */
export function saidNode(source: PopulationRef, attributes: string[], subsets: string[], filter: string | undefined) {
  return {
    id: 'said',
    kind: 'aggregate',
    source,
    ...(attributes.length === 0 ? {} : { attributes: attributes.map((id) => ({ id, attribute: id })) }),
    ...(subsets.length === 0 ? {} : { subsets: subsets.map((id) => ({ id, subset: id })) }),
    ...(filter === undefined ? {} : { filter }),
  }
}

/** A value of a segment that was chosen: the segment, and the value as the page that listed it gave it. */
export interface PickedSegment {
  segment: string
  value: SemanticValue
}

/**
 * A node as it is asked of the entities of a population, of all of them or of those that
 * have the values of segments that were chosen.
 *
 * With nothing chosen, the node is the query. With values chosen, the node hangs under one
 * that tells the entities of the population apart by those segments, and is read under the
 * row of the values chosen, as a report reads the rows a row opens into. So a segment that
 * ranks, ranks among all the entities of the population: what the node itself filters narrows
 * the members of that row, and moves no rank. Where no member has the values chosen together,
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

/** The query that asks for the values a segment has among the entities of a population, each once, in their order. */
export function segmentValuesQuery(source: PopulationRef, segment: string): AskedQuery {
  return { query: { root: { id: 'values', kind: 'aggregate', source, segments: [{ id: 'value', segment }] } } }
}
