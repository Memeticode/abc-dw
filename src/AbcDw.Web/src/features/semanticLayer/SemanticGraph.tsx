import { useQuery } from '@tanstack/react-query'
import { useMemo, useState, type MouseEvent } from 'react'
import { useNavigate } from 'react-router'
import { getSemanticLayer, semanticKeys, type SemanticLayer } from '../../api/semantic'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import type { GraphLayout } from '../../components/layeredLayout'
import { useGraphLayout } from '../../components/useGraphLayout'
import { GraphLayoutChoice } from '../dataTransformation/GraphLayoutChoice'
import {
  drawSemanticLayer,
  headerHeight,
  markWidth,
  padding,
  rowHeight,
  ruleGap,
  shortened,
  yOfRow,
  type GraphBox,
  type GraphLine,
  type LineEnd,
} from './graphDrawing'
import { useOpenBoxes } from './useOpenBoxes'

/** A crow's foot, where the many things that lead somewhere are: three prongs that meet a little way out from the box. */
const crowsFoot = ({ x, y, away }: LineEnd) =>
  `M ${x + away * 12} ${y} L ${x} ${y - 6} M ${x + away * 12} ${y} L ${x} ${y + 6} M ${x + away * 12} ${y} L ${x} ${y}`

/** A bar, where the one thing that is led to is. */
const bar = ({ x, y, away }: LineEnd) => `M ${x + away * 8} ${y - 6} L ${x + away * 8} ${y + 6}`

/** What the pointer is over: a box, or a line. */
type Pointed = { box: string } | { line: string }

/**
 * The semantic layer drawn, which is what the feature opens on: a box for each entity with
 * its populations inside it, and a line for each relation field to the entity it leads to. A
 * box shows its fields when it is opened, one at a time or all at once: those of each thing,
 * and then what is said of all of them together. The browser remembers which were open. An
 * entity and a population each lead to their page.
 */
export function SemanticGraphView() {
  const layer = useQuery({ queryKey: semanticKeys.layer, queryFn: getSemanticLayer })
  const [layout, chooseLayout] = useGraphLayout('semantic-graph')
  const [open, setOpen] = useOpenBoxes()

  const withFields = (layer.data?.entities ?? []).filter(
    (entity) => entity.attributeFields.length + entity.relationFields.length + entity.populationFields.length > 0,
  )
  const allOpen = withFields.length > 0 && withFields.every((entity) => open.has(entity.id))

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <div className="detail-title">
            <h2>Graph</h2>
          </div>
          <p className="muted">
            Each entity, under what its things are called together, with its populations inside it, and a line for each
            relation to the entity it leads to: the crow&apos;s foot is at the many that lead, and the bar at the one
            they lead to. A dashed line is something a population says of all its members. An entity and a population
            each lead to their page.
          </p>
        </div>
        <div className="detail-actions level">
          <button
            type="button"
            className="button"
            disabled={withFields.length === 0}
            aria-pressed={allOpen}
            onClick={() => setOpen(allOpen ? new Set() : new Set(withFields.map((entity) => entity.id)))}
          >
            {allOpen ? 'Hide the fields' : 'Show the fields'}
          </button>
          <GraphLayoutChoice
            layout={layout}
            onChoose={chooseLayout}
            titles={{
              horizontal: 'An entity stands to the right of the entities it leads to',
              vertical: 'An entity stands below the entities it leads to',
            }}
          />
        </div>
      </header>

      {layer.isPending ? (
        <Loading label="Reading the semantic layer…" />
      ) : layer.isError ? (
        <div className="pad">
          <ErrorNote error={layer.error} onRetry={() => layer.refetch()} />
        </div>
      ) : layer.data.entities.length === 0 ? (
        <EmptyState title="There is nothing to draw yet">
          The graph shows the entities, their populations, and the relations between them, once there are some. Define
          an entity from the list on the left.
        </EmptyState>
      ) : (
        <div className="detail-body">
          <Drawing
            layer={layer.data}
            open={open}
            onToggle={(entity) => {
              const next = new Set(open)
              if (!next.delete(entity)) {
                next.add(entity)
              }

              setOpen(next)
            }}
            layout={layout}
          />
          <p className="graph-legend">
            <svg width="10" height="10" viewBox="0 0 10 10" aria-hidden="true">
              <circle className="mapped-dot mapped" cx="5" cy="5" r="3.5" />
            </svg>
            mapped to data
            <svg width="10" height="10" viewBox="0 0 10 10" aria-hidden="true">
              <circle className="mapped-dot" cx="5" cy="5" r="3.5" />
            </svg>
            not mapped yet
          </p>
        </div>
      )}
    </div>
  )
}

function Drawing({
  layer,
  open,
  onToggle,
  layout,
}: {
  layer: SemanticLayer
  open: ReadonlySet<string>
  onToggle: (entity: string) => void
  layout: GraphLayout
}) {
  const navigate = useNavigate()
  const { boxes, lines, width, height } = useMemo(() => drawSemanticLayer(layer, open, layout), [layer, open, layout])

  // The pointer comes before the keyboard: while it is over something, that is what stands out.
  const [pointed, setPointed] = useState<Pointed | null>(null)
  const [focused, setFocused] = useState<string | null>(null)
  const marked: Pointed | null = pointed ?? (focused === null ? null : { box: focused })
  const lineStandsOut = (line: GraphLine) =>
    marked !== null &&
    ('box' in marked ? marked.box === line.from.key || marked.box === line.to.key : marked.line === line.key)
  const boxStandsOut = (box: GraphBox) =>
    marked !== null &&
    ('box' in marked
      ? marked.box === box.key
      : lines.some((line) => line.key === marked.line && (line.from === box || line.to === box)))

  // An ordinary click stays in the page. One that asks for a new tab is left to the browser.
  const go = (to: string) => (event: MouseEvent) => {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey) return
    event.preventDefault()
    void navigate(to)
  }

  return (
    <div className="dependency-graph source-diagram semantic-graph">
      <svg
        width={width}
        height={height}
        viewBox={`0 0 ${width} ${height}`}
        role="group"
        aria-label="The entities of the semantic layer, their populations, and the relations between them"
      >
        {[...lines]
          .sort((a, b) => Number(lineStandsOut(a)) - Number(lineStandsOut(b)))
          .map((line) => (
            <g
              key={line.key}
              className={`er-line${line.isOfPopulation ? ' of-population' : ''}${lineStandsOut(line) ? ' emphasized' : ''}`}
            >
              <path className="course" d={line.path} />
              {!line.isOfPopulation && <path d={crowsFoot(line.start)} />}
              <path d={bar(line.end)} />
            </g>
          ))}

        {/* A line is too thin to point at, so each has a wide band over it that is not seen and is what the pointer finds. */}
        {lines.map((line) => (
          <path
            key={line.key}
            className="dependency-line-reach"
            d={line.path}
            onMouseEnter={() => setPointed({ line: line.key })}
            onMouseLeave={() => setPointed(null)}
          >
            <title>{line.says}</title>
          </path>
        ))}

        {lines.map((line) => (
          <text
            key={line.key}
            className={`line-label${lineStandsOut(line) ? ' emphasized' : ''}`}
            textAnchor={line.labelAt.anchor}
            x={line.labelAt.x}
            y={line.labelAt.y}
          >
            {line.label}
          </text>
        ))}

        {boxes.map((box) => (
          <g
            key={box.key}
            className={`er-box${boxStandsOut(box) ? ' emphasized' : ''}`}
            onMouseEnter={() => setPointed({ box: box.key })}
            onMouseLeave={() => setPointed(null)}
            onFocus={() => setFocused(box.key)}
            onBlur={() => setFocused(null)}
          >
            <rect className="er-frame" x={box.x} y={box.y} width={box.width} height={box.height} rx={6} />
            <path
              className="er-header"
              d={
                `M ${box.x} ${box.y + headerHeight} V ${box.y + 6} Q ${box.x} ${box.y} ${box.x + 6} ${box.y} ` +
                `H ${box.x + box.width - 6} Q ${box.x + box.width} ${box.y} ${box.x + box.width} ${box.y + 6} ` +
                `V ${box.y + headerHeight} Z`
              }
            />

            {box.hasFields && (
              <g
                className={`box-toggle${box.isOpen ? ' open' : ''}`}
                role="button"
                tabIndex={0}
                aria-expanded={box.isOpen}
                aria-label={`${box.isOpen ? 'Hide' : 'Show'} the fields of ${box.title}`}
                onClick={() => onToggle(box.key)}
                onKeyDown={(event) => {
                  if (event.key === 'Enter' || event.key === ' ') {
                    event.preventDefault()
                    onToggle(box.key)
                  }
                }}
              >
                <title>{box.isOpen ? 'Hide its fields' : 'Show its fields'}</title>
                <rect x={box.x + 3} y={box.y + 4} width={20} height={headerHeight - 8} rx={4} />
                <path
                  d={
                    box.isOpen
                      ? `M ${box.x + 9} ${box.y + 13} l 4 4 l 4 -4`
                      : `M ${box.x + 11} ${box.y + 11} l 4 4 l -4 4`
                  }
                />
              </g>
            )}

            <a href={box.to} onClick={go(box.to)}>
              <title>{box.says}</title>
              <text className="er-title" x={box.x + padding + 16} y={box.y + 19}>
                {shortened(box.title)}
              </text>
            </a>
            <circle
              className={box.isMapped ? 'mapped-dot mapped' : 'mapped-dot'}
              cx={box.x + box.width - padding - 3}
              cy={box.y + headerHeight / 2}
              r={3.5}
            >
              <title>{box.isMapped ? 'Mapped to data' : 'Not mapped yet'}</title>
            </circle>

            {box.rules.map((first) => (
              <path
                key={first}
                className="box-rule"
                d={`M ${box.x} ${yOfRow(box, first) - rowHeight / 2 - ruleGap / 2 + 1} h ${box.width}`}
              />
            ))}

            {box.rows.map((row, index) => {
              const middle = yOfRow(box, index)
              if (row.is === 'caption') {
                return (
                  <text key={row.key} className="er-tag" x={box.x + padding} y={middle + 4}>
                    <title>{row.says}</title>
                    {shortened(row.text)}
                  </text>
                )
              }

              const words = (
                <>
                  <title>{row.says}</title>
                  {row.is === 'population' ? (
                    <circle
                      className={row.isMapped ? 'mapped-dot mapped' : 'mapped-dot'}
                      cx={box.x + padding + 4}
                      cy={middle}
                      r={3.5}
                    />
                  ) : (
                    row.isKey && (
                      <text className="er-mark" x={box.x + padding - 2} y={middle + 4}>
                        K
                      </text>
                    )
                  )}
                  <text className="er-column" x={box.x + padding + markWidth} y={middle + 4}>
                    {shortened(row.text)}
                  </text>
                  {row.note !== '' && (
                    <text className="er-type" textAnchor="end" x={box.x + box.width - padding} y={middle + 4}>
                      {shortened(row.note, 28)}
                    </text>
                  )}
                </>
              )
              return row.to === null ? (
                <g key={row.key} className={row.isKey ? 'er-row key' : 'er-row'}>
                  {words}
                </g>
              ) : (
                <a key={row.key} className="er-row population" href={row.to} onClick={go(row.to)}>
                  {/* The whole row is what is pointed at, not only its letters. */}
                  <rect
                    className="row-reach"
                    x={box.x + 2}
                    y={middle - rowHeight / 2}
                    width={box.width - 4}
                    height={rowHeight}
                    rx={3}
                  />
                  {words}
                </a>
              )
            })}
          </g>
        ))}
      </svg>
    </div>
  )
}
