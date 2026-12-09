import { useMemo } from 'react'
import { useNavigate } from 'react-router'
import { relationText } from '../../api/dataSources'
import type { TransformationGraph, TransformationRead } from '../../api/transformations'
import { readPath } from './paths'

// The chains a transformation is part of, drawn: a box for each thing, a line from each to what reads it.

/**
 * Which way the chains run. As it is, what something reads stands to its left, so from a
 * transformation its dependencies are followed from right to left, and what is built on it
 * stands to its right. Set to false, the whole drawing is mirrored.
 */
const dependenciesOnTheLeft = true

const boxHeight = 42
const rowGap = 14
const columnGap = 64
const margin = 12
const letterWidth = 7.3
const longestLabel = 34

interface Box {
  key: string
  node: TransformationRead
  label: string
  column: number
  x: number
  y: number
  width: number
}

const kindText = (node: TransformationRead) =>
  node.kind === 'SourceDataset' ? 'dataset' : node.kind === 'Reference' ? 'reference' : 'transformation'

/** What a box says: a transformation by its ID, anything else by where it is in the database. */
const labelOf = (node: TransformationRead) => (node.kind === 'Transformation' ? node.id : relationText(node.relation))

const shortened = (label: string) => (label.length > longestLabel ? `${label.slice(0, longestLabel - 1)}…` : label)

/**
 * Where each box goes. A thing stands past everything it reads, so every line runs the same
 * way, and just before the nearest of what reads it. Within a column the boxes are put in the order that keeps them near
 * what they are joined to in the columns beside it, which leaves few lines crossing.
 */
function layOut(graph: TransformationGraph) {
  const nodes = new Map(graph.nodes.map((node) => [relationText(node.relation), node]))
  const edges = graph.edges
    .map((edge) => ({ read: relationText(edge.read), reader: relationText(edge.reader) }))
    .filter((edge) => nodes.has(edge.read) && nodes.has(edge.reader))
  const readsOf = new Map<string, string[]>()
  const readersOf = new Map<string, string[]>()
  for (const edge of edges) {
    readsOf.set(edge.reader, [...(readsOf.get(edge.reader) ?? []), edge.read])
    readersOf.set(edge.read, [...(readersOf.get(edge.read) ?? []), edge.reader])
  }

  const columnOf = new Map<string, number>()
  const place = (key: string, onTheWay: Set<string>): number => {
    const known = columnOf.get(key)
    if (known !== undefined) return known
    // What is registered has no circles. Should the answer hold one all the same, it is cut here.
    if (onTheWay.has(key)) return 0
    onTheWay.add(key)
    const column = Math.max(-1, ...(readsOf.get(key) ?? []).map((read) => place(read, onTheWay))) + 1
    onTheWay.delete(key)
    columnOf.set(key, column)
    return column
  }
  for (const key of nodes.keys()) place(key, new Set())

  // That puts everything as early as can be. Each is now moved up to just before the nearest
  // of what reads it, those furthest on first, so no line is longer than it has to be and
  // few pass under a box.
  for (const key of [...nodes.keys()].sort((a, b) => columnOf.get(b)! - columnOf.get(a)!)) {
    const readers = readersOf.get(key) ?? []
    if (readers.length > 0) {
      columnOf.set(key, Math.max(columnOf.get(key)!, Math.min(...readers.map((reader) => columnOf.get(reader)!)) - 1))
    }
  }

  const columnCount = Math.max(...columnOf.values()) + 1
  let columns: string[][] = Array.from({ length: columnCount }, () => [])
  for (const key of [...nodes.keys()].sort()) columns[columnOf.get(key)!].push(key)

  // Each box moves towards the middle of its neighbours, first going one way, then the other.
  const settle = (neighboursOf: Map<string, string[]>) => {
    const rowOf = new Map(columns.flatMap((column) => column.map((key, row) => [key, row / Math.max(1, column.length - 1)])))
    columns = columns.map((column) => {
      const wish = (key: string) => {
        const neighbours = neighboursOf.get(key) ?? []
        return neighbours.length === 0
          ? rowOf.get(key)!
          : neighbours.reduce((sum, neighbour) => sum + rowOf.get(neighbour)!, 0) / neighbours.length
      }
      // Boxes that wish for the same place stay in the order they were in, so one pass does not undo the last.
      return [...column].sort((a, b) => wish(a) - wish(b) || rowOf.get(a)! - rowOf.get(b)!)
    })
  }
  for (let sweep = 0; sweep < 2; sweep++) {
    settle(readsOf)
    settle(readersOf)
  }

  const widths = columns.map(
    (column) => Math.max(...column.map((key) => Math.max(shortened(labelOf(nodes.get(key)!)).length, 14))) * letterWidth + 24,
  )
  const tallest = Math.max(...columns.map((column) => column.length))
  const height = tallest * boxHeight + (tallest - 1) * rowGap + margin * 2
  const width = widths.reduce((sum, each) => sum + each, 0) + (columnCount - 1) * columnGap + margin * 2

  const boxes = new Map<string, Box>()
  let x = margin
  columns.forEach((column, index) => {
    const columnHeight = column.length * boxHeight + (column.length - 1) * rowGap
    column.forEach((key, row) => {
      const node = nodes.get(key)!
      boxes.set(key, {
        key,
        node,
        label: labelOf(node),
        column: index,
        x: dependenciesOnTheLeft ? x : width - x - widths[index],
        y: (height - columnHeight) / 2 + row * (boxHeight + rowGap),
        width: widths[index],
      })
    })
    x += widths[index] + columnGap
  })

  return { boxes: [...boxes.values()], lines: edges.map((edge) => ({ from: boxes.get(edge.read)!, to: boxes.get(edge.reader)! })), width, height }
}

/** A line from what is read to what reads it, leaving and arriving level. */
function linePath(from: Box, to: Box) {
  const startX = dependenciesOnTheLeft ? from.x + from.width : from.x
  const endX = dependenciesOnTheLeft ? to.x : to.x + to.width
  const startY = from.y + boxHeight / 2
  const endY = to.y + boxHeight / 2
  const bend = (endX - startX) / 2
  return `M ${startX} ${startY} C ${startX + bend} ${startY}, ${endX - bend} ${endY}, ${endX} ${endY}`
}

interface DependencyGraphProps {
  graph: TransformationGraph
  /** The transformation the graph is of, which is drawn apart from the rest. */
  transformationId: string
}

/**
 * The transformation with everything it is built on and everything built on it. An arrow
 * points from what is read to what reads it. A box leads to what it stands for: another
 * transformation to its own dependencies, a dataset or reference to its page.
 */
export function DependencyGraph({ graph, transformationId }: DependencyGraphProps) {
  const navigate = useNavigate()
  const { boxes, lines, width, height } = useMemo(() => layOut(graph), [graph])
  const isOwn = (box: Box) => box.node.kind === 'Transformation' && box.node.id === transformationId
  const own = boxes.find(isOwn)

  return (
    <div className="dependency-graph">
      <svg
        width={width}
        height={height}
        viewBox={`0 0 ${width} ${height}`}
        role="group"
        aria-label={`What ${transformationId} is built on and what is built on it`}
      >
        <defs>
          <marker id="dependency-arrow" viewBox="0 0 8 8" refX="7" refY="4" markerWidth="7" markerHeight="7" orient="auto">
            <path d="M 0 0 L 8 4 L 0 8 z" />
          </marker>
        </defs>
        {lines.map((line) => (
          <path
            key={`${line.from.key}>${line.to.key}`}
            className={`dependency-line${own && (line.from === own || line.to === own) ? ' own' : ''}`}
            d={linePath(line.from, line.to)}
            markerEnd="url(#dependency-arrow)"
          />
        ))}
        {boxes.map((box) => {
          const to = readPath(box.node)
          const drawn = (
            <>
              <title>{`${kindText(box.node)} ${relationText(box.node.relation)}`}</title>
              <rect x={box.x} y={box.y} width={box.width} height={boxHeight} rx={6} />
              <text className="dependency-kind" x={box.x + 12} y={box.y + 16}>
                {kindText(box.node)}
              </text>
              <text className="dependency-label" x={box.x + 12} y={box.y + 32}>
                {shortened(box.label)}
              </text>
            </>
          )
          return isOwn(box) ? (
            <g key={box.key} className="dependency-box own">
              {drawn}
            </g>
          ) : (
            <a
              key={box.key}
              className={`dependency-box ${box.node.kind === 'Transformation' ? 'transformation' : 'outside'}`}
              href={to}
              onClick={(event) => {
                // An ordinary click stays in the page. One that asks for a new tab is left to the browser.
                if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey) return
                event.preventDefault()
                void navigate(to)
              }}
            >
              {drawn}
            </a>
          )
        })}
      </svg>
    </div>
  )
}
