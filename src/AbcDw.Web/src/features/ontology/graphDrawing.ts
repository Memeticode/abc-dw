import type { OntologyGraph, OntologyObjectKind, OntologyRelated } from '../../api/ontology'
import {
  boxHeight,
  layOutLayers,
  type GraphLayout,
  type LayeredEdge,
  type PlacedBox,
} from '../../components/layeredLayout'

// The graph of the ontology as it is drawn: a box for each object and a line for each thing a
// definition says of another object, with where each of them goes.

/** How wide a letter of an ID is, and one of the smaller words above it. */
const letterWidth = 7.3
const smallLetterWidth = 5.8
const longestLabel = 30

/** How tall the box of a relation is: lower than the others, since it sits on the line it stands for. */
const relationHeight = 26

/** How far apart two lines between the same two boxes are drawn. */
const besideLine = 14

/** How far a bow between two boxes of one layer swings out, laid out down and laid out across. */
const bowDown = 30
const bowAcross = 36

/** A box of the drawing: an object of the ontology, where it was put. */
export interface DrawnBox extends PlacedBox {
  object: OntologyRelated
  kind: OntologyObjectKind
  /** What the box says: the ID of a population or a rule, and for a relation what it says of its source. */
  label: string
}

/**
 * What a line stands for. A relation is two lines with its box between them: one from the
 * population it runs from, and one on to the population it runs to.
 */
export type DrawnLineKind = 'subset' | 'relation-from' | 'relation-to' | 'rule-subject' | 'rule-reference'

/** A line of the drawing, from one box to another. */
export interface DrawnLine {
  key: string
  kind: DrawnLineKind
  from: DrawnBox
  to: DrawnBox
  /** What it says, in words, for the one who points at it. */
  says: string
  /** How far it is moved aside, so that it does not lie on the other line between the same two boxes. */
  shift: number
}

export interface Drawing {
  boxes: DrawnBox[]
  lines: DrawnLine[]
  width: number
  height: number
}

/** What a relation says of its source, which is the middle of its ID. */
const predicateOf = (relationId: string) => relationId.split('--')[1] ?? relationId

/** A word cut to what a box has room for. */
export const shortened = (label: string) => (label.length > longestLabel ? `${label.slice(0, longestLabel - 1)}…` : label)

/**
 * Lays a part of the graph out. Populations stand in layers by what they are subsets of: a
 * population past each of its parents. A relation stands between the two populations it runs
 * between where that can be, a rule past what it is about, and a rule whose subject is not in
 * the part past what it refers to.
 *
 * Subsets never run in a circle, and relations may. So a relation that would close a circle
 * stands past its source alone, and its line to its target runs back.
 *
 * @param withRules False to leave the rules out, except the one the part is around.
 */
export function drawGraph(graph: OntologyGraph, layout: GraphLayout, withRules: boolean): Drawing {
  const objects = new Map(
    graph.nodes
      .filter((node) => node.kind !== null && (withRules || node.kind !== 'Rule' || node.id === graph.focus))
      .map((node) => [node.id, node]),
  )
  const shown = graph.edges.filter(
    (edge) => objects.has(edge.from) && objects.has(edge.to) && objects.has(edge.definedBy),
  )

  // What comes before what, for the layers. It is kept free of circles as it is built.
  const order: LayeredEdge[] = []
  const afterOf = new Map<string, string[]>()
  const reaches = (from: string, to: string): boolean => {
    const seen = new Set<string>()
    const walk = [from]
    while (walk.length > 0) {
      const at = walk.pop()!
      if (at === to) return true
      if (seen.has(at)) continue
      seen.add(at)
      walk.push(...(afterOf.get(at) ?? []))
    }
    return false
  }
  const put = (before: string, after: string) => {
    order.push({ before, after })
    afterOf.set(before, [...(afterOf.get(before) ?? []), after])
  }

  for (const edge of shown) {
    if (edge.kind === 'Subset') put(edge.to, edge.from)
  }
  for (const edge of shown) {
    if (edge.kind !== 'Relation') continue
    put(edge.from, edge.definedBy)
    if (!reaches(edge.to, edge.from)) put(edge.definedBy, edge.to)
  }
  const withSubject = new Set<string>()
  for (const edge of shown) {
    if (edge.kind !== 'RuleSubject') continue
    put(edge.to, edge.from)
    withSubject.add(edge.from)
  }
  for (const edge of shown) {
    if (edge.kind === 'RuleReference' && !withSubject.has(edge.from) && !reaches(edge.from, edge.to)) put(edge.to, edge.from)
  }

  const labelOf = (object: OntologyRelated) => (object.kind === 'Relation' ? predicateOf(object.id) : object.id)
  // A box is as wide as its words: its ID, and for a population what it is called above that.
  const widthOf = (object: OntologyRelated) =>
    object.kind === 'Relation'
      ? Math.max(labelOf(object).length, 4) * letterWidth + 22
      : Math.max(
          Math.max(shortened(object.id).length, 12) * letterWidth,
          object.kind === 'Population' ? shortened(object.name).length * smallLetterWidth : 0,
        ) + 24
  const placed = layOutLayers(
    [...objects.values()].map((object) => ({
      key: object.id,
      width: widthOf(object),
      height: object.kind === 'Relation' ? relationHeight : boxHeight,
    })),
    order,
    { layout },
  )

  const boxes = new Map<string, DrawnBox>(
    [...placed.boxes].map(([key, box]) => {
      const object = objects.get(key)!
      return [key, { ...box, object, kind: object.kind!, label: labelOf(object) }]
    }),
  )
  const line = (kind: DrawnLineKind, from: string, to: string, says: string, shift = 0): DrawnLine => ({
    key: `${kind}/${from}/${to}`,
    kind,
    from: boxes.get(from)!,
    to: boxes.get(to)!,
    says,
    shift,
  })
  const lines = shown.flatMap((edge): DrawnLine[] => {
    switch (edge.kind) {
      case 'Subset':
        return [line('subset', edge.from, edge.to, `${edge.from} is a subset of ${edge.to}`)]
      case 'Relation': {
        const says = `${edge.from} ${predicateOf(edge.definedBy).replaceAll('-', ' ')} ${edge.to}`
        // A relation from a population to itself goes out and comes back between the same two boxes, side by side.
        const aside = edge.from === edge.to ? besideLine / 2 : 0
        return [
          line('relation-from', edge.from, edge.definedBy, says, -aside),
          line('relation-to', edge.definedBy, edge.to, says, aside),
        ]
      }
      case 'RuleSubject':
        return [line('rule-subject', edge.from, edge.to, `${edge.from} is about ${edge.to}`)]
      default:
        return [line('rule-reference', edge.from, edge.to, `${edge.from} refers to ${edge.to}`)]
    }
  })

  // A bow between two boxes of one layer swings out past the layer, which the last layer has no room for by itself.
  const bows = lines.some((each) => each.from.column === each.to.column)
  return {
    boxes: [...boxes.values()],
    lines,
    width: placed.width + (bows && layout === 'horizontal' ? bowAcross : 0),
    height: placed.height + (bows && layout === 'vertical' ? bowDown : 0),
  }
}

/**
 * The path of a line from one box to another, wherever the two stand. It leaves the side of
 * the first box that faces the second and arrives at the side that faces back. Two boxes of
 * one layer are joined by a bow through the room beside the layer.
 *
 * @param shift How far the line is moved aside, along the sides it leaves and arrives at.
 */
export function linePath(from: PlacedBox, to: PlacedBox, layout: GraphLayout, shift = 0): string {
  if (layout === 'vertical') {
    const startX = from.x + from.width / 2 + shift
    const endX = to.x + to.width / 2 + shift
    if (to.y >= from.y + from.height) {
      const startY = from.y + from.height
      const bend = (to.y - startY) / 2
      return `M ${startX} ${startY} C ${startX} ${startY + bend}, ${endX} ${to.y - bend}, ${endX} ${to.y}`
    }
    if (to.y + to.height <= from.y) {
      const endY = to.y + to.height
      const bend = (from.y - endY) / 2
      return `M ${startX} ${from.y} C ${startX} ${from.y - bend}, ${endX} ${endY + bend}, ${endX} ${endY}`
    }
    const startY = from.y + from.height
    const endY = to.y + to.height
    const out = Math.max(startY, endY) + bowDown
    return `M ${startX} ${startY} C ${startX} ${out}, ${endX} ${out}, ${endX} ${endY}`
  }

  const startY = from.y + from.height / 2 + shift
  const endY = to.y + to.height / 2 + shift
  if (to.x >= from.x + from.width) {
    const startX = from.x + from.width
    const bend = (to.x - startX) / 2
    return `M ${startX} ${startY} C ${startX + bend} ${startY}, ${to.x - bend} ${endY}, ${to.x} ${endY}`
  }
  if (to.x + to.width <= from.x) {
    const endX = to.x + to.width
    const bend = (from.x - endX) / 2
    return `M ${from.x} ${startY} C ${from.x - bend} ${startY}, ${endX + bend} ${endY}, ${endX} ${endY}`
  }
  const startX = from.x + from.width
  const endX = to.x + to.width
  const out = Math.max(startX, endX) + bowAcross
  return `M ${startX} ${startY} C ${out} ${startY}, ${out} ${endY}, ${endX} ${endY}`
}
