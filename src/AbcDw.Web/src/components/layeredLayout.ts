// Where the boxes of a graph go when they are drawn in layers: each thing past everything it
// comes after, so that the lines run the same way. It serves the graph of the transformations
// and the diagram of a data source, and knows nothing of what is drawn in a box.

/**
 * How a drawing is laid out. Across, what comes before something stands beside it and the
 * chains run from side to side. Down, it stands above it and the chains run from top to
 * bottom, which suits a graph that is wider than it is deep.
 */
export type GraphLayout = 'horizontal' | 'vertical'

/** How tall the place of a box is at least. A box that is lower stands in the middle of its place. */
export const boxHeight = 42

const rowGap = 14
const columnGap = 64
/** Laid out down: the room between one level and the next, and between the boxes of a level. */
const levelGap = 46
const besideGap = 18
const margin = 12

/** Something to give a place to. */
export interface LayeredNode {
  key: string
  /** How wide its box is at least. */
  width: number
  /**
   * How tall its box is, when it is not as tall as the place of a box. A lower one stands in
   * the middle of such a place, and a taller one has a place as tall as itself.
   */
  height?: number
}

/** That one thing comes before another: the line between them runs from the first to the second. */
export interface LayeredEdge {
  before: string
  after: string
}

/** A box where it was put. */
export interface PlacedBox {
  key: string
  /** Which layer it is in, counted from the one nothing comes before. */
  column: number
  x: number
  y: number
  width: number
  height: number
}

/** The boxes where they were put, and how much room the drawing takes. */
export interface LayeredLayout {
  boxes: Map<string, PlacedBox>
  width: number
  height: number
}

export interface LayeredOptions {
  layout: GraphLayout
  /** Laid out across, whether the layers run from right to left. From left to right unless told otherwise. */
  mirrored?: boolean
  /**
   * Laid out across, whether every box of a layer is as wide as the widest of them, so that
   * they line up on both sides. Otherwise each keeps its width and stands in the middle of its layer.
   */
  sameWidthInLayer?: boolean
  /**
   * The room between the boxes of a layer, when they need more than usual, such as for what is
   * drawn where a line meets a box: laid out across, between one box and the one under it, and
   * laid out down, between one box and the one beside it.
   */
  gapInLayer?: number
  /**
   * Laid out across, the room between one layer and the next, when it has to hold more than
   * the lines, such as what is written on them.
   */
  gapBetweenLayers?: number
}

/**
 * Where each box goes. A thing stands past everything that comes before it, so every line runs
 * the same way, and just before the nearest of what comes after it. Within a layer the boxes
 * are put in the order that keeps them near what they are joined to in the layers beside it,
 * which leaves few lines crossing.
 *
 * What comes before what is not supposed to run in a circle. Where it does all the same, the
 * circle is cut at the place it is found, and the line that closes it runs the other way.
 * An edge that names something that is not among the nodes is left out.
 */
export function layOutLayers(
  given: readonly LayeredNode[],
  givenEdges: readonly LayeredEdge[],
  { layout, mirrored = false, sameWidthInLayer = false, gapInLayer, gapBetweenLayers = columnGap }: LayeredOptions,
): LayeredLayout {
  const nodes = new Map(given.map((node) => [node.key, node]))
  if (nodes.size === 0) {
    return { boxes: new Map(), width: margin * 2, height: margin * 2 }
  }

  const edges = givenEdges.filter((edge) => nodes.has(edge.before) && nodes.has(edge.after))
  const beforeOf = new Map<string, string[]>()
  const afterOf = new Map<string, string[]>()
  for (const edge of edges) {
    beforeOf.set(edge.after, [...(beforeOf.get(edge.after) ?? []), edge.before])
    afterOf.set(edge.before, [...(afterOf.get(edge.before) ?? []), edge.after])
  }

  const columnOf = new Map<string, number>()
  const place = (key: string, onTheWay: Set<string>): number => {
    const known = columnOf.get(key)
    if (known !== undefined) return known
    // A circle is cut here.
    if (onTheWay.has(key)) return 0
    onTheWay.add(key)
    const column = Math.max(-1, ...(beforeOf.get(key) ?? []).map((before) => place(before, onTheWay))) + 1
    onTheWay.delete(key)
    columnOf.set(key, column)
    return column
  }
  for (const key of nodes.keys()) place(key, new Set())

  // That puts everything as early as can be. Each is now moved up to just before the nearest
  // of what comes after it, those furthest on first, so no line is longer than it has to be and
  // few pass under a box.
  for (const key of [...nodes.keys()].sort((a, b) => columnOf.get(b)! - columnOf.get(a)!)) {
    const after = afterOf.get(key) ?? []
    if (after.length > 0) {
      columnOf.set(key, Math.max(columnOf.get(key)!, Math.min(...after.map((each) => columnOf.get(each)!)) - 1))
    }
  }

  // Where a circle was cut, what was found first stands a layer further on than it needs to, and
  // the first layer can be left with nothing in it. The layers that hold something are counted anew.
  const used = [...new Set(columnOf.values())].sort((a, b) => a - b)
  for (const [key, column] of columnOf) columnOf.set(key, used.indexOf(column))

  const columnCount = used.length
  const columns: string[][] = Array.from({ length: columnCount }, () => [])
  for (const key of [...nodes.keys()].sort()) columns[columnOf.get(key)!].push(key)

  // Each box moves towards the middle of its neighbours. The columns are gone through one at a time, first
  // from the start with what comes before each box, then from the end with what comes after it, so each column
  // is put in order against one that has been put in order already. A place is how far down its column a box
  // stands, from 0 to 1, so columns of different lengths can be compared.
  const settle = (index: number, neighboursOf: Map<string, string[]>) => {
    const placeOf = new Map(columns.flatMap((column) => column.map((key, row) => [key, (row + 0.5) / column.length])))
    const wish = (key: string) => {
      const neighbours = neighboursOf.get(key) ?? []
      return neighbours.length === 0
        ? placeOf.get(key)!
        : neighbours.reduce((sum, neighbour) => sum + placeOf.get(neighbour)!, 0) / neighbours.length
    }
    // Boxes that wish for the same place stay in the order they were in.
    columns[index] = [...columns[index]].sort((a, b) => wish(a) - wish(b) || placeOf.get(a)! - placeOf.get(b)!)
  }
  for (let sweep = 0; sweep < 2; sweep++) {
    for (let index = 1; index < columnCount; index++) settle(index, beforeOf)
    for (let index = columnCount - 2; index >= 0; index--) settle(index, afterOf)
  }

  const widthOf = (key: string) => nodes.get(key)!.width
  const heightOf = (key: string) => nodes.get(key)!.height ?? boxHeight
  const placeHeightOf = (key: string) => Math.max(heightOf(key), boxHeight)
  const boxes = new Map<string, PlacedBox>()

  if (layout === 'vertical') {
    // A column of the order above is a level here: its boxes side by side, each as wide as its own words,
    // and the level in the middle of the drawing. A level is as tall as the tallest place in it.
    const beside = gapInLayer ?? besideGap
    const levelWidths = columns.map(
      (level) => level.reduce((sum, key) => sum + widthOf(key), 0) + (level.length - 1) * beside,
    )
    const levelHeights = columns.map((level) => Math.max(...level.map(placeHeightOf)))
    const width = Math.max(...levelWidths) + margin * 2
    const height = levelHeights.reduce((sum, each) => sum + each, 0) + (columnCount - 1) * levelGap + margin * 2
    let y = margin
    columns.forEach((level, index) => {
      let x = (width - levelWidths[index]) / 2
      for (const key of level) {
        boxes.set(key, {
          key,
          column: index,
          x,
          y: y + (levelHeights[index] - heightOf(key)) / 2,
          width: widthOf(key),
          height: heightOf(key),
        })
        x += widthOf(key) + beside
      }
      y += levelHeights[index] + levelGap
    })
    return { boxes, width, height }
  }

  const widths = columns.map((column) => Math.max(...column.map(widthOf)))
  const under = gapInLayer ?? rowGap
  const columnHeights = columns.map(
    (column) => column.reduce((sum, key) => sum + placeHeightOf(key), 0) + (column.length - 1) * under,
  )
  const height = Math.max(...columnHeights) + margin * 2
  const width = widths.reduce((sum, each) => sum + each, 0) + (columnCount - 1) * gapBetweenLayers + margin * 2

  let x = margin
  columns.forEach((column, index) => {
    let y = (height - columnHeights[index]) / 2
    for (const key of column) {
      const own = sameWidthInLayer ? widths[index] : widthOf(key)
      const left = (mirrored ? width - x - widths[index] : x) + (widths[index] - own) / 2
      boxes.set(key, {
        key,
        column: index,
        x: left,
        y: y + (placeHeightOf(key) - heightOf(key)) / 2,
        width: own,
        height: heightOf(key),
      })
      y += placeHeightOf(key) + under
    }
    x += widths[index] + gapBetweenLayers
  })

  return { boxes, width, height }
}
