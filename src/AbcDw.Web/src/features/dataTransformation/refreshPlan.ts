import { useQuery } from '@tanstack/react-query'
import { relationText } from '../../api/dataSources'
import {
  getWholeGraph,
  transformationKeys,
  type RefreshExecution,
  type RefreshScope,
  type TransformationGraph,
} from '../../api/transformations'

// What a refresh covers, worked out from the graph the way the server works it out: the
// transformations that are chosen, with what they read and what reads them where that is
// asked, each after the ones among them that it reads.

/**
 * Why a transformation is part of a run: it was chosen, the run took along what the chosen
 * ones read (upstream) or what reads them (downstream), or, for a run that took along both,
 * which of the two it was can no longer be told from the graph.
 */
export type Inclusion = 'chosen' | 'upstream' | 'downstream' | 'included'

/** One transformation of a refresh that is to be started, in the order the run would take it. */
export interface PlannedRefresh {
  id: string
  as: Exclude<Inclusion, 'included'>
}

/** Ordinal order, as the server compares IDs. */
const ordinal = (a: string, b: string) => (a < b ? -1 : a > b ? 1 : 0)

/** What each transformation reads among the transformations, and what reads it, by ID. */
function linksOf(graph: TransformationGraph) {
  const idOf = new Map(
    graph.nodes.filter((node) => node.kind === 'Transformation').map((node) => [relationText(node.relation), node.id]),
  )
  const reads = new Map<string, Set<string>>([...idOf.values()].map((id) => [id, new Set<string>()]))
  const readers = new Map<string, Set<string>>([...idOf.values()].map((id) => [id, new Set<string>()]))
  for (const edge of graph.edges) {
    const read = idOf.get(relationText(edge.read))
    const reader = idOf.get(relationText(edge.reader))
    if (read === undefined || reader === undefined) continue
    reads.get(reader)!.add(read)
    readers.get(read)!.add(reader)
  }
  return { reads, readers }
}

/** Everything that can be reached from some transformations by following one kind of link, directly or through others. */
function reach(from: Iterable<string>, next: Map<string, Set<string>>): Set<string> {
  const found = new Set<string>()
  const toFollow = [...from]
  while (toFollow.length > 0) {
    for (const each of next.get(toFollow.pop()!) ?? []) {
      if (!found.has(each)) {
        found.add(each)
        toFollow.push(each)
      }
    }
  }
  return found
}

/**
 * What a run would refresh, in its order: the chosen transformations, what they read when
 * upstream is asked, and what reads them when downstream is asked, each after the ones among
 * them that it reads, and the one whose ID comes first where that leaves a choice. Also
 * whether that is every transformation there is, which makes the run one of all of them.
 */
export function planRefresh(
  graph: TransformationGraph,
  chosen: ReadonlySet<string>,
  upstream: boolean,
  downstream: boolean,
): { plan: PlannedRefresh[]; everything: boolean } {
  const { reads, readers } = linksOf(graph)
  const known = [...chosen].filter((id) => reads.has(id))
  const above = upstream ? reach(known, reads) : new Set<string>()
  const below = downstream ? reach(known, readers) : new Set<string>()
  const covered = new Set([...known, ...above, ...below])

  const waitingFor = new Map([...covered].map((id) => [id, [...reads.get(id)!].filter((read) => covered.has(read)).length]))
  const ready = [...covered].filter((id) => waitingFor.get(id) === 0).sort(ordinal)
  const ordered: string[] = []
  while (ready.length > 0) {
    const next = ready.shift()!
    ordered.push(next)
    for (const reader of readers.get(next)!) {
      if (!covered.has(reader)) continue
      const left = waitingFor.get(reader)! - 1
      waitingFor.set(reader, left)
      if (left === 0) {
        ready.push(reader)
        ready.sort(ordinal)
      }
    }
  }

  // What reads each other in a circle cannot be put in order, and the server refuses to start
  // the run. It is listed last, so that the run is not shown as smaller than it is.
  ordered.push(...[...covered].filter((id) => !ordered.includes(id)).sort(ordinal))

  return {
    plan: ordered.map((id) => ({ id, as: chosen.has(id) ? 'chosen' : above.has(id) ? 'upstream' : 'downstream' })),
    everything: covered.size > 1 && covered.size === reads.size,
  }
}

/**
 * Why each transformation of a run is part of it. The run records which ones were asked for,
 * and its scope says what it took along: what they read, what reads them, or both. Only for
 * both does the graph have to tell which, and then it is the graph as it is now, which can
 * have changed since the run.
 */
export function useInclusionOf(
  scope: RefreshScope | undefined,
  executions: RefreshExecution[],
): (execution: RefreshExecution) => Inclusion {
  const both = scope === 'SelectedWithUpstreamAndDownstream'
  const graph = useQuery({ queryKey: transformationKeys.graphNow, queryFn: getWholeGraph, enabled: both })

  const asked = executions.filter((each) => each.requested).map((each) => each.transformationId)
  const links = both && graph.data !== undefined ? linksOf(graph.data) : null
  const above = links === null ? null : reach(asked.filter((id) => links.reads.has(id)), links.reads)
  const below = links === null ? null : reach(asked.filter((id) => links.readers.has(id)), links.readers)

  return (execution) => {
    if (execution.requested) return 'chosen'
    if (scope === 'SelectedWithUpstream') return 'upstream'
    if (scope === 'SelectedWithDownstream') return 'downstream'
    if (above?.has(execution.transformationId)) return 'upstream'
    if (below?.has(execution.transformationId)) return 'downstream'
    return 'included'
  }
}
