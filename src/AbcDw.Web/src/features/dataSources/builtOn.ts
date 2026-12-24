import { relationText, type RelationName } from '../../api/dataSources'
import type { TransformationGraph, TransformationRead } from '../../api/transformations'

/** The transformations built on something, in the order the graph has them. */
export interface BuiltOn {
  /** Those that read it themselves. */
  reading: TransformationRead[]
  /** Those that are reached through these: built on what reads it, however many lie between. */
  beyond: TransformationRead[]
}

/**
 * The transformations of a graph that are built on some relations, such as the view of a
 * dataset, or the two tables of a reference: those that read one of them themselves, apart
 * from those that read them through others.
 */
export function builtOn(graph: TransformationGraph, ...relations: RelationName[]): BuiltOn {
  const readersOf = new Map<string, string[]>()
  for (const edge of graph.edges) {
    const read = relationText(edge.read)
    readersOf.set(read, [...(readersOf.get(read) ?? []), relationText(edge.reader)])
  }

  // From what reads it, on to what reads that, until nothing new is reached.
  const direct = new Set(relations.flatMap((relation) => readersOf.get(relationText(relation)) ?? []))
  const reached = new Set(direct)
  const next = [...direct]
  while (next.length > 0) {
    for (const reader of readersOf.get(next.pop()!) ?? []) {
      if (!reached.has(reader)) {
        reached.add(reader)
        next.push(reader)
      }
    }
  }

  const transformations = graph.nodes.filter((node) => node.kind === 'Transformation')
  return {
    reading: transformations.filter((node) => direct.has(relationText(node.relation))),
    beyond: transformations.filter((node) => {
      const table = relationText(node.relation)
      return reached.has(table) && !direct.has(table)
    }),
  }
}
