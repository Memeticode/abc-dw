import { allLabelOf, labelOf, type Entity, type SemanticLayer } from '../../api/semantic'
import { allOfThem } from './inherited'
import { layOutLayers, type GraphLayout } from '../../components/layeredLayout'
import { entityPath, heldWord, kindHeldWord, kindWord, populationPath } from './words'

// The semantic layer as a drawing: a box for each entity, headed by what all its things are
// called together, with its populations inside it, and under them when the box is open the
// fields of each thing and then what is said of all of them together, and a line for each
// relation field to the entity it leads to. This works out what is in each box, where each box
// goes, and how each line runs.

/** How wide a letter of a name is, in the monospaced type the names are in. */
const letterWidth = 7.3
/** How wide a letter is in the smaller type of what stands at the end of a row. */
const smallLetterWidth = 6.3
export const headerHeight = 30
export const rowHeight = 20
export const padding = 10
/** The room before a name for what marks it: whether a population is mapped, or a field is part of the key. */
export const markWidth = 16
/** The room between the parts of an open box, such as its populations and its fields, where a rule is drawn. */
export const ruleGap = 7
const longestName = 36

export const shortened = (text: string, longest = longestName) =>
  text.length > longest ? `${text.slice(0, longest - 1)}…` : text

/**
 * A row of a box: a population of the entity, one of its fields, or the words that head the
 * fields that are said of all its things together.
 */
export interface GraphRow {
  key: string
  is: 'population' | 'field' | 'caption'
  text: string
  /** What stands at the end of the row: what a field holds or leads to. Nothing for a population. */
  note: string
  /** For a field, whether it is part of the key. */
  isKey: boolean
  /** For a population, whether it has a mapping. */
  isMapped: boolean
  /** For a population, the address of its page. */
  to: string | null
  /** What pointing at the row says. */
  says: string
}

/** The box of an entity. */
export interface GraphBox {
  /** The ID of the entity. */
  key: string
  /** What all the things of the entity are called together. */
  title: string
  /** What one of them is called. */
  one: string
  to: string
  isMapped: boolean
  /** Whether its fields are shown. */
  isOpen: boolean
  hasFields: boolean
  /**
   * Its populations, and after them when it is open the fields of each thing, and then what
   * is said of all of them together under words that say so.
   */
  rows: GraphRow[]
  /** The rows that a rule is drawn over, which are the first of each part but the first part. */
  rules: number[]
  says: string
  x: number
  y: number
  width: number
  height: number
}

/** Where a line ends at a box, and which way it leaves it: 1 to the right, -1 to the left. */
export interface LineEnd {
  x: number
  y: number
  away: 1 | -1
}

/** A line from what leads somewhere to the entity it leads to. */
export interface GraphLine {
  key: string
  from: GraphBox
  to: GraphBox
  /** Whether it is a relation of a population, which is of all its members together, and not of each thing of an entity. */
  isOfPopulation: boolean
  /** The ID of the field, and in brackets the fields of the other entity that lead back to the many, shortened when long. */
  label: string
  says: string
  path: string
  /** Where the line leaves what leads, and where it arrives. */
  start: LineEnd
  end: LineEnd
  /** Where its label goes: beside where the line leaves, written away from the box. */
  labelAt: { x: number; y: number; anchor: 'start' | 'end' }
}

export interface SemanticGraph {
  boxes: GraphBox[]
  lines: GraphLine[]
  width: number
  height: number
}

type Content = Omit<GraphBox, 'x' | 'y' | 'width' | 'height'>

function contentOf(entity: Entity, layer: SemanticLayer, isOpen: boolean): Content {
  const entityLabel = (id: string) => labelOf(layer.entities.find((each) => each.id === id) ?? { id })
  const populationLabel = (id: string) => labelOf(layer.populations.find((each) => each.id === id) ?? { id })
  const mapped = new Set(layer.populationMappings.map((each) => each.population))
  const keys = new Set(entity.keyFields)

  const populations: GraphRow[] = layer.populations
    .filter((population) => population.comprisedOf === entity.id)
    .map((population) => ({
      key: `population:${population.id}`,
      is: 'population',
      text: labelOf(population),
      note: '',
      isKey: false,
      isMapped: mapped.has(population.id),
      to: populationPath(population.id),
      says:
        `Population ${population.id}, ${mapped.has(population.id) ? 'which is mapped' : 'which is not mapped yet'}` +
        (population.description === undefined ? '' : `\n\n${population.description}`),
    }))

  const field = (id: string, note: string, says: string): GraphRow => ({
    key: `field:${id}`,
    is: 'field',
    text: id,
    note,
    isKey: keys.has(id),
    isMapped: false,
    to: null,
    says: `${says}${keys.has(id) ? ', part of the key' : ''}`,
  })
  const fields: GraphRow[] = [
    ...entity.attributeFields.map((each) =>
      field(each.id, kindHeldWord(each.kind, each.forms), `${each.id}: ${kindHeldWord(each.kind, each.forms)}`),
    ),
    ...entity.relationFields.map((each) =>
      field(each.id, `→ ${entityLabel(each.target)}`, `${each.id} leads to one of ${entityLabel(each.target)}`),
    ),
    ...entity.populationFields.map((each) =>
      field(each.id, `⇉ ${populationLabel(each.target)}`, `${each.id} leads to many: ${populationLabel(each.target)}`),
    ),
  ]

  // What is said of all of them together. Its fields have IDs of their own, which one of them
  // can share with a field of each thing, so their rows are told apart from those.
  const ofAll = (id: string, note: string, says: string, expression: string | undefined): GraphRow => ({
    key: `all:${id}`,
    is: 'field',
    text: id,
    note,
    isKey: false,
    isMapped: false,
    to: null,
    says: `${says}${expression === undefined ? '' : `, worked out as ${expression}`}`,
  })
  const said = entity.universalPopulation
  const fieldsOfAll: GraphRow[] = [
    ...(said?.segmentFields ?? []).map((each) =>
      ofAll(
        each.id,
        each.target !== undefined ? `→ ${entityLabel(each.target)}` : kindWord(each.kind ?? 'text'),
        `${each.id}: what they and every population of them are told apart by`,
        each.expression,
      ),
    ),
    ...(said?.attributeFields ?? []).map((each) =>
      ofAll(
        each.id,
        kindHeldWord(each.kind, each.forms),
        `${each.id}: said of them together, and of every population of them`,
        each.expression,
      ),
    ),
  ]
  const caption: GraphRow = {
    key: 'caption:all',
    is: 'caption',
    text: allOfThem(entity),
    note: '',
    isKey: false,
    isMapped: false,
    to: null,
    says: 'What is said of them together, which every population of them has too',
  }

  // The parts of the box, each with a rule over it but the first. A box that is not open has its populations alone.
  const parts = [populations, ...(isOpen ? [fields, fieldsOfAll.length === 0 ? [] : [caption, ...fieldsOfAll]] : [])].filter(
    (part) => part.length > 0,
  )
  const rules = parts.slice(0, -1).reduce<number[]>((starts, part) => [...starts, (starts.at(-1) ?? 0) + part.length], [])

  const isMapped = layer.entityMappings.some((each) => each.entity === entity.id)
  return {
    key: entity.id,
    title: allLabelOf(entity),
    one: labelOf(entity),
    to: entityPath(entity.id),
    isMapped,
    isOpen,
    hasFields: fields.length + fieldsOfAll.length > 0,
    rows: parts.flat(),
    rules,
    says:
      `Entity ${entity.id}, ${isMapped ? 'which is mapped' : 'which is not mapped yet'}` +
      (entity.description === undefined ? '' : `\n\n${entity.description}`),
  }
}

function sizeOf(box: Content) {
  // The control that opens the box, the title, and the mark that says whether the entity is mapped.
  const forTitle = 18 + shortened(box.title).length * (letterWidth + 0.6) + 22
  const forRows = box.rows.map(
    (row) =>
      markWidth +
      shortened(row.text).length * letterWidth +
      (row.note === '' ? 0 : 18 + shortened(row.note, 28).length * smallLetterWidth),
  )
  return {
    width: Math.ceil(Math.max(170, forTitle, ...forRows) + padding * 2),
    height: headerHeight + box.rows.length * rowHeight + box.rules.length * ruleGap + (box.rows.length > 0 ? 6 : 2),
  }
}

/** How far down a box the middle of a row is, or of its heading when no row is named. */
export function yOfRow(box: GraphBox, row: number | null): number {
  if (row === null) return box.y + headerHeight / 2
  const rulesOver = box.rules.filter((first) => first <= row).length
  return box.y + headerHeight + rulesOver * ruleGap + row * rowHeight + rowHeight / 2
}

/**
 * The course of a line: from the side of what leads that faces the entity it leads to, to the
 * side of that entity that faces back. Boxes that stand over each other are joined on their
 * right, as an entity that leads to itself is.
 */
function courseOf(from: GraphBox, fromRow: number | null, to: GraphBox) {
  // An entity that leads to itself while its fields are hidden has a line from its heading to
  // its heading: it leaves a little under the middle and comes back a little over it, so it is seen.
  const toItsOwnHeading = from === to && fromRow === null
  const fromY = yOfRow(from, fromRow) + (toItsOwnHeading ? 7 : 0)
  const toY = yOfRow(to, null) - (toItsOwnHeading ? 7 : 0)

  let start: LineEnd
  let end: LineEnd
  if (from.x >= to.x + to.width) {
    start = { x: from.x, y: fromY, away: -1 }
    end = { x: to.x + to.width, y: toY, away: 1 }
  } else if (from.x + from.width <= to.x) {
    start = { x: from.x + from.width, y: fromY, away: 1 }
    end = { x: to.x, y: toY, away: -1 }
  } else {
    start = { x: from.x + from.width, y: fromY, away: 1 }
    end = { x: to.x + to.width, y: toY, away: 1 }
  }

  const bend =
    start.away === end.away ? 30 + Math.abs(start.x - end.x) / 2 : Math.max(30, Math.abs(end.x - start.x) / 2)
  return {
    path:
      `M ${start.x} ${start.y} C ${start.x + start.away * bend} ${start.y}, ` +
      `${end.x + end.away * bend} ${end.y}, ${end.x} ${end.y}`,
    start,
    end,
  }
}

/** How far over or under its line a label stands: over it, and when that place is taken under it, and so on outwards. */
const labelOffsets = [-5, 13, -16, 24, -27, 35, -38, 46]

/**
 * Where the label of each line goes: beside where the line leaves its box, past the crow's
 * foot, where the line still runs level. Lines that leave from the same place, as those of a
 * box that hides its fields do, have their labels one over another.
 */
function placeLabels(lines: Omit<GraphLine, 'labelAt'>[]): GraphLine[] {
  const taken: { from: number; to: number; y: number }[] = []
  return lines.map((line) => {
    const width = line.label.length * smallLetterWidth
    const x = line.start.x + line.start.away * 17
    const from = line.start.away === 1 ? x : x - width
    const isFree = (y: number) =>
      !taken.some((other) => Math.abs(other.y - y) < 10 && from < other.to + 4 && other.from < from + width + 4)
    const y = line.start.y + (labelOffsets.find((offset) => isFree(line.start.y + offset)) ?? labelOffsets[0])
    taken.push({ from, to: from + width, y })
    return { ...line, labelAt: { x, y, anchor: line.start.away === 1 ? 'start' : 'end' } }
  })
}

/**
 * The drawing of a semantic layer. An entity stands past the entities it leads to, so most
 * lines run the same way, and where entities lead to one another in a circle it is cut.
 *
 * @param open The IDs of the entities whose boxes show their fields.
 */
export function drawSemanticLayer(layer: SemanticLayer, open: ReadonlySet<string>, layout: GraphLayout): SemanticGraph {
  const contents = layer.entities.map((entity) => contentOf(entity, layer, open.has(entity.id)))
  const sizes = new Map(contents.map((content) => [content.key, sizeOf(content)]))
  const known = new Set(layer.entities.map((entity) => entity.id))

  const leads = [
    ...layer.entities.flatMap((entity) =>
      entity.relationFields.map((field) => ({ from: entity.id, row: `field:${field.id}`, to: field.target, field, of: null })),
    ),
    ...layer.populations.flatMap((population) =>
      population.relationFields.map((field) => ({
        from: population.comprisedOf,
        row: `population:${population.id}`,
        to: field.target,
        field,
        of: population,
      })),
    ),
  ].filter((lead) => known.has(lead.from) && known.has(lead.to))

  // What is written on each line: the ID of the field, and in brackets the fields of the entity
  // led to that lead back to the many, which are the other side of the same relation.
  const labelled = leads.map((lead) => {
    const back =
      lead.of !== null
        ? []
        : (layer.entities.find((entity) => entity.id === lead.to)?.populationFields ?? []).filter(
            (field) =>
              field.relation === lead.field.id &&
              layer.populations.find((population) => population.id === field.target)?.comprisedOf === lead.from,
          )
    return {
      ...lead,
      back,
      label: shortened(back.length === 0 ? lead.field.id : `${lead.field.id} (${back.map((field) => field.id).join(', ')})`, 40),
    }
  })

  const placed = layOutLayers(
    contents.map((content) => ({ key: content.key, ...sizes.get(content.key)! })),
    leads.filter((lead) => lead.from !== lead.to).map((lead) => ({ before: lead.to, after: lead.from })),
    {
      layout,
      // Room between the boxes of a layer for the marks where lines meet them, and for the lines to pass.
      gapInLayer: layout === 'vertical' ? 84 : 30,
      // And between the layers for the longest of what is written on the lines, with the marks at both ends.
      gapBetweenLayers: Math.max(64, ...labelled.map((lead) => lead.label.length * smallLetterWidth + 44)),
    },
  )
  const boxes = new Map<string, GraphBox>(
    contents.map((content) => {
      const at = placed.boxes.get(content.key)!
      return [content.key, { ...content, x: at.x, y: at.y, width: at.width, height: at.height }]
    }),
  )

  const lines = labelled.map((lead) => {
    const from = boxes.get(lead.from)!
    const to = boxes.get(lead.to)!
    const row = from.rows.findIndex((each) => each.key === lead.row)
    const forms = 'forms' in lead.field ? lead.field.forms : []
    return {
      key: `${lead.from}/${lead.row}`,
      from,
      to,
      isOfPopulation: lead.of !== null,
      label: lead.label,
      says:
        lead.of !== null
          ? `${labelOf(lead.of)} says of all its members: ${lead.field.id}, ${heldWord(to.one, forms)}`
          : `${from.one}.${lead.field.id} leads to one of ${to.one}` +
            lead.back.map((field) => `, and ${to.one}.${field.id} leads back to the many`).join(''),
      ...courseOf(from, row < 0 ? null : row, to),
    }
  })

  // A little room on the right for the line of an entity that leads to itself, which leaves it
  // there, and as much as the labels need that are written out to the right.
  const withLabels = placeLabels(lines)
  const labelsEnd = Math.max(
    0,
    ...withLabels.map((line) => (line.labelAt.anchor === 'start' ? line.labelAt.x + line.label.length * smallLetterWidth + 12 : 0)),
  )
  return {
    boxes: [...boxes.values()],
    lines: withLabels,
    width: Math.max(placed.width + 40, labelsEnd),
    height: placed.height,
  }
}
