import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useId, useMemo, useState } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router'
import { ApiError } from '../../api/client'
import { getGraph, listObjects, ontologyKeys, type OntologyGraph } from '../../api/ontology'
import { Combobox } from '../../components/Combobox'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import type { GraphLayout } from '../../components/layeredLayout'
import { useGraphLayout } from '../../components/useGraphLayout'
import { drawGraph, linePath, shortened, type DrawnBox, type DrawnLine, type DrawnLineKind } from './graphDrawing'
import { kindWord } from './ontologyText'
import { graphPath, graphPathOf, objectPathOf } from './paths'

/** How far from its object a part of the graph can be asked to reach, as the API has it. */
const mostSteps = 5

const layouts: { id: GraphLayout; label: string; title: string }[] = [
  { id: 'vertical', label: 'Vertical', title: 'What a population is a subset of stands above it' },
  { id: 'horizontal', label: 'Horizontal', title: 'What a population is a subset of stands to its left' },
]

/**
 * The ontology drawn: a box for each population and each rule, a small box on its line for
 * each relation, and a line for each thing one definition says of another. It is all of it,
 * or the part around one object, which is how a large ontology is looked at: a box leads to
 * the part around it, and the box in the middle to its page.
 */
export function OntologyGraphView() {
  const pickId = useId()
  const navigate = useNavigate()
  const [searchParams] = useSearchParams()
  const focus = searchParams.get('focus')
  const asked = Number(searchParams.get('steps') ?? 1)
  const steps = Number.isInteger(asked) ? Math.min(Math.max(asked, 1), mostSteps) : 1

  const graph = useQuery({
    queryKey: ontologyKeys.graph(focus, steps),
    queryFn: () => getGraph(focus, steps),
    // The drawing stays as it is until the next one is there.
    placeholderData: keepPreviousData,
  })
  // What can be put in the middle: every object there is.
  const objects = useQuery({ queryKey: ontologyKeys.list({}), queryFn: () => listObjects() })
  const [layout, chooseLayout] = useGraphLayout('ontology-graph', 'vertical')
  // The rules are drawn around one object and left out of the whole, until the other is chosen.
  const [rulesChosen, setRulesChosen] = useState<boolean | null>(null)
  const withRules = rulesChosen ?? focus !== null

  const options = useMemo(
    () => (objects.data?.items ?? []).map((each) => ({ value: each.id, label: each.id, detail: each.name })),
    [objects.data],
  )
  const middle = graph.data?.nodes.find((node) => node.id === focus) ?? null
  const noSuchObject = graph.error instanceof ApiError && graph.error.status === 404

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <div className="detail-title">
            <h2>Graph</h2>
          </div>
          <p className="muted">
            {focus === null ? (
              'Every population with what it is a subset of and the relations between them. A box leads to the part of the graph around it.'
            ) : (
              <>
                What is within {steps === 1 ? 'one step' : `${steps} steps`} of{' '}
                <Link className="mono" to={objectPathOf(focus)}>
                  {focus}
                </Link>
                {middle !== null && middle.name !== focus && <> ({middle.name})</>}. A box leads to the part around it,
                and the one in the middle to its page.
              </>
            )}
          </p>
        </div>
        <div className="detail-actions graph-controls">
          <div className="graph-pick">
            <label className="visually-hidden" htmlFor={pickId}>
              Put an object in the middle
            </label>
            <Combobox
              id={pickId}
              options={options}
              value={null}
              adds
              placeholder="Put an object in the middle"
              nothingFound="No object has that in its ID or its name."
              onChange={(id) => void navigate(graphPathOf(id, steps))}
            />
          </div>
          {focus !== null && (
            <>
              <div className="choice" role="group" aria-label="How far the part reaches">
                {[1, 2, 3].map((each) => (
                  <button
                    key={each}
                    type="button"
                    aria-pressed={steps === each}
                    title={each === 1 ? 'What it names and what names it' : `What is within ${each} steps of it`}
                    onClick={() => void navigate(graphPathOf(focus, each))}
                  >
                    {each === 1 ? '1 step' : `${each} steps`}
                  </button>
                ))}
              </div>
              <Link className="button" to={graphPath}>
                Show everything
              </Link>
            </>
          )}
          <label className="check-field graph-option">
            <input type="checkbox" checked={withRules} onChange={(event) => setRulesChosen(event.target.checked)} />
            Rules
          </label>
          <div className="choice" role="group" aria-label="Layout of the graph">
            {layouts.map((each) => (
              <button
                key={each.id}
                type="button"
                title={each.title}
                aria-pressed={layout === each.id}
                onClick={() => chooseLayout(each.id)}
              >
                {each.label}
              </button>
            ))}
          </div>
        </div>
      </header>

      {noSuchObject ? (
        <EmptyState title="There is no such object">
          <p>
            The ontology has no object <strong className="mono">{focus}</strong> to draw the graph around. It may have
            been removed.
          </p>
          <Link className="button" to={graphPath}>
            Show everything
          </Link>
        </EmptyState>
      ) : graph.isError ? (
        <div className="pad">
          <ErrorNote error={graph.error} onRetry={() => graph.refetch()} />
        </div>
      ) : graph.data === undefined ? (
        <Loading label="Reading the graph…" />
      ) : graph.data.nodes.length === 0 ? (
        <EmptyState title="There is nothing to draw yet">
          The graph shows the populations, the relations between them, and their rules, once there are some.
        </EmptyState>
      ) : (
        <div className="detail-body">
          <Drawn graph={graph.data} layout={layout} withRules={withRules} steps={steps} stale={graph.isPlaceholderData} />
          <p className="field-hint graph-legend">
            <span className="legend-line subset" /> is a subset of <span className="legend-line relation" /> a relation,
            from the population it runs from to the one it runs to <span className="legend-line rule" /> a rule and what
            it is about <span className="legend-line reference" /> a rule and what it refers to
          </p>
        </div>
      )}
    </div>
  )
}

/** The arrowheads: one for each kind of line that ends in one, and one for a line that stands out. */
const arrowheads: { id: string; className: string; open: boolean }[] = [
  { id: 'ontology-arrow-subset', className: 'subset', open: true },
  { id: 'ontology-arrow-relation', className: 'relation', open: false },
  { id: 'ontology-arrow-rule', className: 'rule', open: false },
  { id: 'ontology-arrow-emphasized', className: 'emphasized', open: false },
  { id: 'ontology-arrow-subset-emphasized', className: 'subset emphasized', open: true },
]

/** The arrowhead a line ends in: none for the first half of a relation and for a reference. */
function arrowheadOf(kind: DrawnLineKind, standsOut: boolean): string | undefined {
  if (kind === 'subset') return standsOut ? 'ontology-arrow-subset-emphasized' : 'ontology-arrow-subset'
  if (kind === 'relation-to') return standsOut ? 'ontology-arrow-emphasized' : 'ontology-arrow-relation'
  if (kind === 'rule-subject') return standsOut ? 'ontology-arrow-emphasized' : 'ontology-arrow-rule'
  return undefined
}

/** How a line is drawn, by what it stands for: the two halves of a relation alike. */
const lineClass: Record<DrawnLineKind, string> = {
  subset: 'subset',
  'relation-from': 'relation',
  'relation-to': 'relation',
  'rule-subject': 'rule',
  'rule-reference': 'reference',
}

interface DrawnProps {
  graph: OntologyGraph
  layout: GraphLayout
  withRules: boolean
  /** How far a part reaches, which a box that leads to another part keeps. */
  steps: number
  /** True while it is the drawing of what was asked for before, and the next one is being read. */
  stale: boolean
}

/**
 * The drawing itself. What the pointer is over stands out with what it is joined to: a box
 * with its lines, and a line with the two boxes it joins. A box that the keyboard has reached
 * does the same as one the pointer is over.
 */
function Drawn({ graph, layout, withRules, steps, stale }: DrawnProps) {
  const navigate = useNavigate()
  const { boxes, lines, width, height } = useMemo(() => drawGraph(graph, layout, withRules), [graph, layout, withRules])
  const [pointed, setPointed] = useState<string | null>(null)
  const [focused, setFocused] = useState<string | null>(null)
  // The pointer comes before the keyboard: while it is over something, that is what stands out.
  const marked = pointed ?? focused
  const lineStandsOut = (line: DrawnLine) => marked !== null && (marked === line.key || marked === line.from.key || marked === line.to.key)
  const boxStandsOut = (box: DrawnBox) =>
    marked !== null && (marked === box.key || lines.some((line) => line.key === marked && (line.from === box || line.to === box)))

  return (
    <div className={`dependency-graph ontology-graph${stale ? ' stale' : ''}`}>
      <svg
        width={width}
        height={height}
        viewBox={`0 0 ${width} ${height}`}
        role="group"
        aria-label={graph.focus === null ? 'The graph of the ontology' : `The part of the graph around ${graph.focus}`}
      >
        <defs>
          {arrowheads.map((arrowhead) => (
            <marker
              key={arrowhead.id}
              id={arrowhead.id}
              className={arrowhead.className}
              viewBox="0 0 10 10"
              refX="9"
              refY="5"
              markerUnits="userSpaceOnUse"
              markerWidth={arrowhead.open ? 12 : 9}
              markerHeight={arrowhead.open ? 12 : 9}
              orient="auto"
            >
              <path d="M 1 1 L 9 5 L 1 9 z" />
            </marker>
          ))}
        </defs>

        {/* The lines that stand out are drawn last, so no other line crosses over them. */}
        {[...lines]
          .sort((a, b) => Number(lineStandsOut(a)) - Number(lineStandsOut(b)))
          .map((line) => {
            const standsOut = lineStandsOut(line)
            const arrowhead = arrowheadOf(line.kind, standsOut)
            return (
              <path
                key={line.key}
                className={`dependency-line ${lineClass[line.kind]}${standsOut ? ' emphasized' : ''}`}
                d={linePath(line.from, line.to, layout, line.shift)}
                markerEnd={arrowhead === undefined ? undefined : `url(#${arrowhead})`}
              />
            )
          })}

        {/* A line is too thin to point at, so each has a wide band over it that is not seen and is what the pointer finds. */}
        {lines.map((line) => (
          <path
            key={line.key}
            className="dependency-line-reach"
            d={linePath(line.from, line.to, layout, line.shift)}
            onMouseEnter={() => setPointed(line.key)}
            onMouseLeave={() => setPointed(null)}
          >
            <title>{line.says}</title>
          </path>
        ))}

        {boxes.map((box) => {
          const inTheMiddle = box.key === graph.focus
          const to = inTheMiddle ? objectPathOf(box.key) : graphPathOf(box.key, steps)
          const { object } = box
          const said = [
            `${kindWord[box.kind]} ${object.id}${object.name !== object.id ? `: ${object.name}` : ''}`,
            ...(object.statement === null ? [] : [object.statement.replace(/\.$/, '')]),
            inTheMiddle ? 'Open its page' : 'Show what is around it',
          ].join('. ')
          return (
            <a
              key={box.key}
              className={`dependency-box ${box.kind.toLowerCase()}${inTheMiddle ? ' own' : ''}${boxStandsOut(box) ? ' emphasized' : ''}`}
              href={to}
              onMouseEnter={() => setPointed(box.key)}
              onMouseLeave={() => setPointed(null)}
              onFocus={() => setFocused(box.key)}
              onBlur={() => setFocused(null)}
              onClick={(event) => {
                // An ordinary click stays in the page. One that asks for a new tab is left to the browser.
                if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey) return
                event.preventDefault()
                void navigate(to)
              }}
            >
              <title>{said}</title>
              <rect x={box.x} y={box.y} width={box.width} height={box.height} rx={box.kind === 'Relation' ? box.height / 2 : 6} />
              {box.kind === 'Relation' ? (
                <text className="dependency-label" textAnchor="middle" x={box.x + box.width / 2} y={box.y + box.height / 2 + 4}>
                  {box.label}
                </text>
              ) : (
                <>
                  <text className="dependency-kind" x={box.x + 12} y={box.y + 16}>
                    {box.kind === 'Rule' ? 'rule' : shortened(object.name)}
                  </text>
                  <text className="dependency-label" x={box.x + 12} y={box.y + 32}>
                    {shortened(box.label)}
                  </text>
                </>
              )}
            </a>
          )
        })}
      </svg>
    </div>
  )
}
