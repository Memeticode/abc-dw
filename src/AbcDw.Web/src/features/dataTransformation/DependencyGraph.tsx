import { useMemo, useState } from 'react'
import { useNavigate } from 'react-router'
import { relationText, type RelationName } from '../../api/dataSources'
import type { RefreshStatus, TransformationGraph, TransformationRead } from '../../api/transformations'
import type { ValidationSummary } from '../../api/validations'
import { boxHeight, layOutLayers, type GraphLayout } from '../../components/layeredLayout'
import { readPath } from './paths'
import { summaryText } from './validationText'

// Transformations and what they read, drawn: a box for each thing, a line from each to what reads it.

/**
 * Which way the chains run when the drawing is laid out across. As it is, what something reads
 * stands to its left, so from a transformation its dependencies are followed from right to
 * left, and what is built on it stands to its right. Set to false, the drawing is mirrored.
 */
const dependenciesOnTheLeft = true

const letterWidth = 7.3
const longestLabel = 34
/**
 * How wide the box of a transformation is at least when it says how its validations stand
 * beside how its last refresh went: room for the longest of each, Never refreshed and Warnings,
 * with their dots and some air between them. Every such box has it, whatever it says now, so
 * that the drawing stays as it is when what a box says changes.
 */
const twoStandingsWidth = 184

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
 * Where each box goes, as the layout the graphs share puts them: a thing stands past everything
 * it reads, so every line runs the same way, and just before the nearest of what reads it.
 * Laid out across, the boxes of a column are as wide as the widest of them.
 */
function layOut(graph: TransformationGraph, layout: GraphLayout, twoStandings: boolean) {
  const nodes = new Map(graph.nodes.map((node) => [relationText(node.relation), node]))
  const edges = graph.edges
    .map((edge) => ({ read: relationText(edge.read), reader: relationText(edge.reader) }))
    .filter((edge) => nodes.has(edge.read) && nodes.has(edge.reader))

  const widthOf = (node: TransformationRead) => {
    const forItsWords = Math.max(shortened(labelOf(node)).length, 14) * letterWidth + 24
    return twoStandings && node.kind === 'Transformation' ? Math.max(forItsWords, twoStandingsWidth) : forItsWords
  }
  const placed = layOutLayers(
    [...nodes].map(([key, node]) => ({ key, width: widthOf(node) })),
    edges.map((edge) => ({ before: edge.read, after: edge.reader })),
    { layout, mirrored: !dependenciesOnTheLeft, sameWidthInLayer: true },
  )
  const boxes = new Map<string, Box>(
    [...placed.boxes].map(([key, box]) => [key, { ...box, node: nodes.get(key)!, label: labelOf(nodes.get(key)!) }]),
  )

  return {
    boxes: [...boxes.values()],
    lines: edges.map((edge) => ({ from: boxes.get(edge.read)!, to: boxes.get(edge.reader)! })),
    width: placed.width,
    height: placed.height,
  }
}

/**
 * A line from what is read to what reads it. Laid out across it leaves and arrives level, and
 * laid out down it leaves the foot of one box and arrives upright at the head of the other.
 */
function linePath(from: Box, to: Box, layout: GraphLayout) {
  if (layout === 'vertical') {
    const startX = from.x + from.width / 2
    const endX = to.x + to.width / 2
    const startY = from.y + boxHeight
    const bend = (to.y - startY) / 2
    return `M ${startX} ${startY} C ${startX} ${startY + bend}, ${endX} ${to.y - bend}, ${endX} ${to.y}`
  }

  const startX = dependenciesOnTheLeft ? from.x + from.width : from.x
  const endX = dependenciesOnTheLeft ? to.x : to.x + to.width
  const startY = from.y + boxHeight / 2
  const endY = to.y + boxHeight / 2
  const bend = (endX - startX) / 2
  return `M ${startX} ${startY} C ${startX + bend} ${startY}, ${endX - bend} ${endY}, ${endX} ${endY}`
}

interface DependencyGraphProps {
  graph: TransformationGraph
  /** What the drawing is of, for those who cannot see it. */
  label: string
  /**
   * What the graph is of, by where it is in the database: the table of a transformation or the
   * view of a dataset. It is drawn apart from the rest and leads nowhere, as the page is its
   * own. Left out when the graph is of all the transformations.
   */
  of?: RelationName
  /**
   * How the last refresh of a transformation went, or null when it has never been refreshed.
   * When given, each transformation says so in its box, in words and with a dot of the colour
   * that status has elsewhere.
   */
  statusOf?: (transformationId: string) => RefreshStatus | null
  /**
   * How the validations of a transformation stand. When given, a transformation whose
   * validations come to Healthy, Warnings, or Invalid says so at the end of the line its
   * refresh is on, in that word and with a dot of the colour it has elsewhere. One without
   * validations says nothing there, and neither does one where nothing is known to fail while
   * some have yet to be checked. What is pointed at says how many there are and how they went.
   */
  validationsOf?: (transformationId: string) => ValidationSummary | null
  /** How the drawing is laid out. Across, unless told otherwise. */
  layout?: GraphLayout
  /** Where a box leads. As it is, another transformation leads to its dependencies, and a dataset or reference to its page. */
  pathOf?: (node: TransformationRead) => string
}

/**
 * The arrowheads: of a line as it is, of a line of the transformation the graph is of, and of
 * a line that stands out because the pointer is over it or over a box it joins.
 */
const arrowheads = [
  { id: 'dependency-arrow', className: undefined, size: 9 },
  { id: 'dependency-arrow-own', className: 'own', size: 9 },
  { id: 'dependency-arrow-emphasized', className: 'emphasized', size: 12 },
] as const

/** The words for how a transformation's last refresh went. */
const statusText = (status: RefreshStatus | null) => status ?? 'Never refreshed'

/** What the pointer is over: a box, or the line from one box to another. */
type Pointed = { box: string } | { from: string; to: string }

/**
 * Transformations with what they read and what reads them. An arrow points from what is read
 * to what reads it, and a box leads to what it stands for.
 *
 * What the pointer is over stands out with what it is joined to: a box with the lines to and
 * from it, and a line with the two boxes it joins. A box that the keyboard has reached does
 * the same as one the pointer is over.
 */
export function DependencyGraph({
  graph,
  label,
  of,
  statusOf,
  validationsOf,
  layout = 'horizontal',
  pathOf = readPath,
}: DependencyGraphProps) {
  const navigate = useNavigate()
  const twoStandings = validationsOf !== undefined
  const { boxes, lines, width, height } = useMemo(() => layOut(graph, layout, twoStandings), [graph, layout, twoStandings])
  const ownKey = of === undefined ? null : relationText(of)
  const isOwn = (box: Box) => box.key === ownKey
  const own = boxes.find(isOwn)

  // The pointer comes before the keyboard: while it is over something, that is what stands out.
  const [pointed, setPointed] = useState<Pointed | null>(null)
  const [focused, setFocused] = useState<string | null>(null)
  const marked: Pointed | null = pointed ?? (focused === null ? null : { box: focused })
  const lineStandsOut = (line: { from: Box; to: Box }) =>
    marked !== null &&
    ('box' in marked
      ? marked.box === line.from.key || marked.box === line.to.key
      : marked.from === line.from.key && marked.to === line.to.key)
  const boxStandsOut = (box: Box) =>
    marked !== null && ('box' in marked ? marked.box === box.key : marked.from === box.key || marked.to === box.key)

  return (
    <div className="dependency-graph">
      <svg
        width={width}
        height={height}
        viewBox={`0 0 ${width} ${height}`}
        role="group"
        aria-label={label}
      >
        <defs>
          {/* An arrowhead for each way a line is drawn, as big on the screen whatever the width of its line. */}
          {arrowheads.map((arrowhead) => (
            <marker
              key={arrowhead.id}
              id={arrowhead.id}
              className={arrowhead.className}
              viewBox="0 0 8 8"
              refX="7"
              refY="4"
              markerUnits="userSpaceOnUse"
              markerWidth={arrowhead.size}
              markerHeight={arrowhead.size}
              orient="auto"
            >
              <path d="M 0 0 L 8 4 L 0 8 z" />
            </marker>
          ))}
        </defs>

        {/* The lines that stand out are drawn last, so no other line crosses over them. */}
        {[...lines]
          .sort((a, b) => Number(lineStandsOut(a)) - Number(lineStandsOut(b)))
          .map((line) => {
            const ofOwn = own !== undefined && (line.from === own || line.to === own)
            const standsOut = lineStandsOut(line)
            return (
              <path
                key={`${line.from.key}>${line.to.key}`}
                className={`dependency-line${ofOwn ? ' own' : ''}${standsOut ? ' emphasized' : ''}`}
                d={linePath(line.from, line.to, layout)}
                markerEnd={`url(#${(standsOut ? arrowheads[2] : ofOwn ? arrowheads[1] : arrowheads[0]).id})`}
              />
            )
          })}

        {/* A line is too thin to point at, so each has a wide band over it that is not seen and is what the pointer finds. */}
        {lines.map((line) => (
          <path
            key={`${line.from.key}>${line.to.key}`}
            className="dependency-line-reach"
            d={linePath(line.from, line.to, layout)}
            onMouseEnter={() => setPointed({ from: line.from.key, to: line.to.key })}
            onMouseLeave={() => setPointed(null)}
          >
            <title>{`${line.to.label} reads ${line.from.label}`}</title>
          </path>
        ))}
        {boxes.map((box) => {
          const to = pathOf(box.node)
          const status = statusOf && box.node.kind === 'Transformation' ? { is: statusOf(box.node.id) } : null
          const validations = validationsOf && box.node.kind === 'Transformation' ? validationsOf(box.node.id) : null
          const standing = validations?.status ?? null
          const drawn = (
            <>
              <title>
                {`${kindText(box.node)} ${relationText(box.node.relation)}${status ? `: ${statusText(status.is).toLowerCase()}` : ''}` +
                  (validations !== null && validations.total > 0 ? `. ${summaryText(validations)}` : '')}
              </title>
              <rect x={box.x} y={box.y} width={box.width} height={boxHeight} rx={6} />
              {status === null ? (
                <text className="dependency-kind" x={box.x + 12} y={box.y + 16}>
                  {kindText(box.node)}
                </text>
              ) : (
                <>
                  <circle className={`dependency-status ${(status.is ?? 'never').toLowerCase()}`} cx={box.x + 16} cy={box.y + 12.5} r={4} />
                  <text className="dependency-kind" x={box.x + 25} y={box.y + 16}>
                    {statusText(status.is)}
                  </text>
                </>
              )}
              {standing !== null && (
                <>
                  <text className="dependency-kind" textAnchor="end" x={box.x + box.width - 25} y={box.y + 16}>
                    {standing}
                  </text>
                  <circle className={`dependency-status ${standing.toLowerCase()}`} cx={box.x + box.width - 16} cy={box.y + 12.5} r={4} />
                </>
              )}
              <text className="dependency-label" x={box.x + 12} y={box.y + 32}>
                {shortened(box.label)}
              </text>
            </>
          )
          const emphasized = boxStandsOut(box) ? ' emphasized' : ''
          const pointer = {
            onMouseEnter: () => setPointed({ box: box.key }),
            onMouseLeave: () => setPointed(null),
          }
          return isOwn(box) ? (
            <g key={box.key} className={`dependency-box own${emphasized}`} {...pointer}>
              {drawn}
            </g>
          ) : (
            <a
              key={box.key}
              className={`dependency-box ${box.node.kind === 'Transformation' ? 'transformation' : 'outside'}${emphasized}`}
              href={to}
              {...pointer}
              onFocus={() => setFocused(box.key)}
              onBlur={() => setFocused(null)}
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
