import { useQuery } from '@tanstack/react-query'
import { useMemo, useState } from 'react'
import { useNavigate } from 'react-router'
import {
  dataSourceKeys,
  getDataSourceDiagram,
  relationText,
  type DataSource,
  type DataSourceDiagram,
  type RelationConstraint,
  type RelationName,
} from '../../api/dataSources'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { layOutLayers, type GraphLayout } from '../../components/layeredLayout'
import { useGraphLayout } from '../../components/useGraphLayout'
import { GraphLayoutChoice } from '../dataTransformation/GraphLayoutChoice'

// The datasets of a source drawn as the tables of an entity-relationship diagram: a box for
// each, with its columns, and a line for each foreign key between the relations behind them,
// with a crow's foot where the rows that refer are and a bar where the row they refer to is.

/** How wide a letter of a name is, in the monospaced type the names are in. */
const letterWidth = 7.3
/** How wide a letter of a type is, in the smaller type the types are in. */
const smallLetterWidth = 6.3
const headerHeight = 30
const rowHeight = 20
/** The room before a column's name for whether it is part of the key or of a foreign key. */
const markWidth = 38
const padding = 10
const longestName = 36

const shortened = (text: string, longest = longestName) =>
  text.length > longest ? `${text.slice(0, longest - 1)}…` : text

/** A column as its box shows it. */
interface Row {
  name: string
  /** The kind registered for a column of a dataset, or the database's type for one of another relation. */
  type: string
  isKey: boolean
  isForeign: boolean
  /** Whether it may hold no value, or null when that is not known. */
  isNullable: boolean | null
}

/** A box: a dataset, or a relation a foreign key refers to that no dataset reads. */
interface Entity {
  key: string
  relation: RelationName
  title: string
  isRegistered: boolean
  rows: Row[]
  /** Where the box leads. */
  to: string
  /** Something to say in the box in place of its columns, or null. */
  note: string | null
}

interface Box extends Entity {
  x: number
  y: number
  width: number
  height: number
}

/** A foreign key, from a box of the relation whose rows refer to a box of the one they refer to. */
interface Line {
  key: string
  from: Box
  /** Which row of `from` the line leaves from, or null for its heading, when the box does not show the column. */
  fromRow: number | null
  to: Box
  toRow: number | null
  foreignKey: RelationConstraint
  /** Whether a row may refer to nothing, because a column of the key may hold no value. */
  isOptional: boolean
}

/** The marks before a column's name. */
const markOf = (row: Row) => [row.isKey ? 'PK' : '', row.isForeign ? 'FK' : ''].filter((mark) => mark !== '').join(' ')

function entitiesOf(diagram: DataSourceDiagram, sourcePath: string): Entity[] {
  const keysOf = new Map(diagram.keys.map((relation) => [relationText(relation.relation), relation.keys]))
  const rowsOf = (relation: RelationName, columns: { name: string; type: string; isNullable: boolean | null }[]) => {
    const keys = keysOf.get(relationText(relation)) ?? []
    const key = new Set(keys.find((each) => each.kind === 'PrimaryKey')?.columns ?? [])
    const foreign = new Set(keys.filter((each) => each.kind === 'ForeignKey').flatMap((each) => each.columns))
    return columns.map((column) => ({ ...column, isKey: key.has(column.name), isForeign: foreign.has(column.name) }))
  }

  return [
    ...diagram.datasets.map((dataset) => ({
      key: `dataset:${dataset.id}`,
      relation: dataset.backingRelation,
      title: dataset.id,
      isRegistered: true,
      rows: rowsOf(
        dataset.backingRelation,
        dataset.columns.map((column) => ({ name: column.name, type: column.dataKind, isNullable: column.isNullable })),
      ),
      to: `${sourcePath}/datasets/${encodeURIComponent(dataset.id)}`,
      note: null,
    })),
    ...diagram.otherRelations.map((other) => ({
      key: `relation:${relationText(other.relation)}`,
      relation: other.relation,
      title: relationText(other.relation),
      isRegistered: false,
      rows: rowsOf(
        other.relation,
        (other.columns ?? []).map((column) => ({ name: column.name, type: column.typeName, isNullable: column.isNullable })),
      ),
      to: `${sourcePath}/relations/${encodeURIComponent(other.relation.schema)}/${encodeURIComponent(other.relation.name)}`,
      note: other.columns === null ? 'Its columns could not be read' : null,
    })),
  ]
}

function sizeOf(entity: Entity) {
  const forTitle = shortened(entity.title).length * (letterWidth + 0.6) + (entity.isRegistered ? 0 : 100)
  const forRows = entity.rows.map(
    (row) => markWidth + shortened(row.name).length * letterWidth + 18 + shortened(row.type, 24).length * smallLetterWidth,
  )
  const forNote = entity.note === null ? 0 : entity.note.length * smallLetterWidth
  return {
    width: Math.ceil(Math.max(160, forTitle, forNote, ...forRows) + padding * 2),
    height: headerHeight + Math.max(entity.rows.length, 1) * rowHeight + 6,
  }
}

/**
 * Where each box goes, as the layout the graphs share puts them: a table stands past the
 * tables it refers to, so most lines run the same way, and where tables refer to one another
 * in a circle it is cut. A table that refers to itself has a line that leaves it and comes back.
 */
function layOut(diagram: DataSourceDiagram, sourcePath: string, layout: GraphLayout) {
  const entities = entitiesOf(diagram, sourcePath)
  const sizes = new Map(entities.map((entity) => [entity.key, sizeOf(entity)]))

  // The boxes of a relation: as many as there are datasets that read it, or one that stands for it.
  const boxesOf = new Map<string, Entity[]>()
  for (const entity of entities) {
    const relation = relationText(entity.relation)
    boxesOf.set(relation, [...(boxesOf.get(relation) ?? []), entity])
  }

  const joins = diagram.keys.flatMap((relation) =>
    relation.keys
      .filter((key) => key.kind === 'ForeignKey' && key.referencedRelation !== null)
      .flatMap((foreignKey) =>
        (boxesOf.get(relationText(relation.relation)) ?? []).flatMap((from) =>
          (boxesOf.get(relationText(foreignKey.referencedRelation!)) ?? []).map((to) => ({ from, to, foreignKey })),
        ),
      ),
  )

  const placed = layOutLayers(
    entities.map((entity) => ({ key: entity.key, ...sizes.get(entity.key)! })),
    joins.filter((join) => join.from !== join.to).map((join) => ({ before: join.to.key, after: join.from.key })),
    // Room between the tables of a layer for the marks where lines meet them, and for the lines to pass.
    { layout, gapInLayer: layout === 'vertical' ? 72 : 28 },
  )
  const boxes = new Map<string, Box>(
    entities.map((entity) => {
      const at = placed.boxes.get(entity.key)!
      return [entity.key, { ...entity, x: at.x, y: at.y, width: at.width, height: at.height }]
    }),
  )

  const rowOf = (box: Box, column: string | undefined) => {
    const index = box.rows.findIndex((row) => row.name === column)
    return index < 0 ? null : index
  }
  const lines: Line[] = joins.map(({ from, to, foreignKey }) => {
    const fromBox = boxes.get(from.key)!
    const toBox = boxes.get(to.key)!
    return {
      key: `${from.key}>${to.key}:${foreignKey.name}`,
      from: fromBox,
      fromRow: rowOf(fromBox, foreignKey.columns[0]),
      to: toBox,
      toRow: rowOf(toBox, foreignKey.referencedColumns[0]),
      foreignKey,
      isOptional: foreignKey.columns.some(
        (column) => fromBox.rows.find((row) => row.name === column)?.isNullable === true,
      ),
    }
  })

  // A little room on the right for the line of a table that refers to itself, which leaves it there.
  return { boxes: [...boxes.values()], lines, width: placed.width + 40, height: placed.height }
}

/** How far down a box the line of a row arrives, or of its heading when there is no row. */
const yOf = (box: Box, row: number | null) =>
  row === null ? box.y + headerHeight / 2 : box.y + headerHeight + row * rowHeight + rowHeight / 2

/** Where a line ends at a box, and which way it leaves it: 1 to the right, -1 to the left. */
interface End {
  x: number
  y: number
  away: 1 | -1
}

/**
 * The course of a line: from the side of the table it refers to that faces the table whose
 * rows refer, to the side of that table that faces back. Boxes that stand over each other are
 * joined on their right, as a table that refers to itself is.
 */
function courseOf(line: Line): { path: string; from: End; to: End } {
  const { from, to } = line
  const fromY = yOf(from, line.fromRow)
  const toY = yOf(to, line.toRow)

  let start: End
  let end: End
  if (from.x >= to.x + to.width) {
    start = { x: to.x + to.width, y: toY, away: 1 }
    end = { x: from.x, y: fromY, away: -1 }
  } else if (from.x + from.width <= to.x) {
    start = { x: to.x, y: toY, away: -1 }
    end = { x: from.x + from.width, y: fromY, away: 1 }
  } else {
    start = { x: to.x + to.width, y: toY, away: 1 }
    end = { x: from.x + from.width, y: fromY, away: 1 }
  }

  const bend =
    start.away === end.away ? 30 + Math.abs(start.x - end.x) / 2 : Math.max(30, Math.abs(end.x - start.x) / 2)
  return {
    path:
      `M ${start.x} ${start.y} C ${start.x + start.away * bend} ${start.y}, ` +
      `${end.x + end.away * bend} ${end.y}, ${end.x} ${end.y}`,
    from: end,
    to: start,
  }
}

/** A crow's foot, where the many rows that refer are: three prongs that meet a little way out from the box. */
const crowsFoot = ({ x, y, away }: End) =>
  `M ${x + away * 12} ${y} L ${x} ${y - 6} M ${x + away * 12} ${y} L ${x} ${y + 6} M ${x + away * 12} ${y} L ${x} ${y}`

/**
 * Where the one row that is referred to is: two bars when a row that refers always has one,
 * and a bar and a ring when it may have none.
 */
function oneMark({ x, y, away }: End, isOptional: boolean) {
  return (
    <>
      <path d={`M ${x + away * 7} ${y - 6} L ${x + away * 7} ${y + 6}`} />
      {isOptional ? (
        <circle cx={x + away * 16} cy={y} r={4} />
      ) : (
        <path d={`M ${x + away * 12} ${y - 6} L ${x + away * 12} ${y + 6}`} />
      )}
    </>
  )
}

/** What a line says when it is pointed at: which columns refer to which, and under what name. */
function lineText(line: Line) {
  const columns = (box: Box, names: string[]) => names.map((name) => `${box.title}.${name}`).join(', ')
  return (
    `${columns(line.from, line.foreignKey.columns)} refers to ${columns(line.to, line.foreignKey.referencedColumns)}` +
    ` (${line.foreignKey.name})${line.foreignKey.isValidated ? '' : '. The database does not vouch that every row keeps it.'}`
  )
}

/** What the pointer is over: a box, or a line. */
type Pointed = { box: string } | { line: string }

/**
 * The diagram of a source: its datasets as tables, and the foreign keys between the relations
 * behind them, read from where they are each time the diagram is opened. A table a foreign key
 * refers to that is not registered is drawn in grey, and leads to where it can be looked at
 * and registered. A dataset leads to its page.
 */
export function SourceDiagram({ source }: { source: DataSource }) {
  const diagram = useQuery({
    queryKey: dataSourceKeys.diagram(source.id),
    queryFn: () => getDataSourceDiagram(source.id),
  })
  const [layout, chooseLayout] = useGraphLayout('source-diagram')

  return (
    <div className="detail-body">
      <div className="diagram-head">
        <p className="muted">
          Each dataset with its columns, and a line for each foreign key between the tables behind them, as the
          database has them now. The crow&apos;s foot is at the table whose rows refer, and the bars at the one they
          refer to; a ring says that a row may refer to nothing. A table in grey is referred to and not registered.
        </p>
        <GraphLayoutChoice
          layout={layout}
          onChoose={chooseLayout}
          titles={{
            horizontal: 'A table stands to the right of the tables it refers to',
            vertical: 'A table stands below the tables it refers to',
          }}
        />
      </div>

      {diagram.isPending ? (
        <Loading label="Reading the keys…" />
      ) : diagram.isError ? (
        <ErrorNote error={diagram.error} onRetry={() => diagram.refetch()} />
      ) : diagram.data.datasets.length === 0 ? (
        <EmptyState title="There is nothing to draw yet">
          The diagram shows the datasets of the source, and the foreign keys between the tables behind them, once
          there are some.
        </EmptyState>
      ) : (
        <>
          {diagram.data.keysError !== null && (
            <div className="note" role="status">
              <p>The keys could not be read, so no line joins the tables. {diagram.data.keysError}</p>
            </div>
          )}
          <Drawing
            diagram={diagram.data}
            sourcePath={`/data-sources/sources/${encodeURIComponent(source.id)}`}
            layout={layout}
            label={`The datasets of ${source.id} and the foreign keys between them`}
          />
        </>
      )}
    </div>
  )
}

function Drawing({
  diagram,
  sourcePath,
  layout,
  label,
}: {
  diagram: DataSourceDiagram
  sourcePath: string
  layout: GraphLayout
  label: string
}) {
  const navigate = useNavigate()
  const { boxes, lines, width, height } = useMemo(
    () => layOut(diagram, sourcePath, layout),
    [diagram, sourcePath, layout],
  )

  // The pointer comes before the keyboard: while it is over something, that is what stands out.
  const [pointed, setPointed] = useState<Pointed | null>(null)
  const [focused, setFocused] = useState<string | null>(null)
  const marked: Pointed | null = pointed ?? (focused === null ? null : { box: focused })
  const lineStandsOut = (line: Line) =>
    marked !== null &&
    ('box' in marked ? marked.box === line.from.key || marked.box === line.to.key : marked.line === line.key)
  const boxStandsOut = (box: Box) =>
    marked !== null &&
    ('box' in marked
      ? marked.box === box.key
      : lines.some((line) => line.key === marked.line && (line.from === box || line.to === box)))

  return (
    <div className="dependency-graph source-diagram">
      <svg width={width} height={height} viewBox={`0 0 ${width} ${height}`} role="group" aria-label={label}>
        {[...lines]
          .sort((a, b) => Number(lineStandsOut(a)) - Number(lineStandsOut(b)))
          .map((line) => {
            const course = courseOf(line)
            return (
              <g key={line.key} className={`er-line${lineStandsOut(line) ? ' emphasized' : ''}`}>
                <path d={course.path} />
                <path d={crowsFoot(course.from)} />
                {oneMark(course.to, line.isOptional)}
              </g>
            )
          })}

        {/* A line is too thin to point at, so each has a wide band over it that is not seen and is what the pointer finds. */}
        {lines.map((line) => (
          <path
            key={line.key}
            className="dependency-line-reach"
            d={courseOf(line).path}
            onMouseEnter={() => setPointed({ line: line.key })}
            onMouseLeave={() => setPointed(null)}
          >
            <title>{lineText(line)}</title>
          </path>
        ))}

        {boxes.map((box) => (
          <a
            key={box.key}
            className={`er-box${box.isRegistered ? '' : ' other'}${boxStandsOut(box) ? ' emphasized' : ''}`}
            href={box.to}
            onMouseEnter={() => setPointed({ box: box.key })}
            onMouseLeave={() => setPointed(null)}
            onFocus={() => setFocused(box.key)}
            onBlur={() => setFocused(null)}
            onClick={(event) => {
              // An ordinary click stays in the page. One that asks for a new tab is left to the browser.
              if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey) return
              event.preventDefault()
              void navigate(box.to)
            }}
          >
            <title>
              {box.isRegistered
                ? `Dataset ${box.title}, which reads ${relationText(box.relation)}`
                : `${box.title}, which a foreign key refers to and which is not registered. Open it to look at it and register it.`}
            </title>
            <rect className="er-frame" x={box.x} y={box.y} width={box.width} height={box.height} rx={6} />
            <path
              className="er-header"
              d={
                `M ${box.x} ${box.y + headerHeight} V ${box.y + 6} Q ${box.x} ${box.y} ${box.x + 6} ${box.y} ` +
                `H ${box.x + box.width - 6} Q ${box.x + box.width} ${box.y} ${box.x + box.width} ${box.y + 6} ` +
                `V ${box.y + headerHeight} Z`
              }
            />
            <text className="er-title" x={box.x + padding} y={box.y + 19}>
              {shortened(box.title)}
            </text>
            {!box.isRegistered && (
              <text className="er-tag" textAnchor="end" x={box.x + box.width - padding} y={box.y + 19}>
                not registered
              </text>
            )}
            {box.note !== null && (
              <text className="er-type" x={box.x + padding} y={box.y + headerHeight + 14}>
                {box.note}
              </text>
            )}
            {box.rows.map((row, index) => {
              const y = box.y + headerHeight + index * rowHeight + 14
              return (
                <g key={row.name} className={row.isKey ? 'er-row key' : 'er-row'}>
                  <text className="er-mark" x={box.x + padding} y={y}>
                    {markOf(row)}
                  </text>
                  <text className="er-column" x={box.x + padding + markWidth} y={y}>
                    {shortened(row.name)}
                  </text>
                  <text className="er-type" textAnchor="end" x={box.x + box.width - padding} y={y}>
                    {shortened(row.type, 24)}
                  </text>
                </g>
              )
            })}
          </a>
        ))}
      </svg>
    </div>
  )
}
