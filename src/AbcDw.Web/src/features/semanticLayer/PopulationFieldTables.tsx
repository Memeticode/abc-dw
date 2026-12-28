import type { ReactNode } from 'react'
import { Link } from 'react-router'
import {
  labelOf,
  type PopulationAttributeField,
  type PopulationMapping,
  type PopulationRelationField,
  type PopulationSegmentField,
  type SemanticLayer,
} from '../../api/semantic'
import { FieldTable, type FieldRow } from './FieldTable'
import type { Had } from './inherited'
import { entityPath, formsWord, kindHeldWord, kindWord } from './words'

// The fields of a population as one table: those an entity says of all its things, on the page
// of the entity, and those a population has, on its own page, where the ones it has from its
// entity say so. Each field says its type, what it holds, and where it comes from: the formula
// that works it out, or the column of the dataset that holds it worked out.

/** Something that is not there, said in its place. */
const none = (text: string) => <span className="null">{text}</span>

/** Parts of a cell with a dot between them. */
const joined = (parts: ReactNode[]) =>
  parts.map((part, index) => (
    <span key={index}>
      {index > 0 && ' · '}
      {part}
    </span>
  ))

/**
 * The fields of a population: its segments, its attributes, and the things it says of all its
 * members, in that order.
 *
 * @param reads Where its fields can be read from: its mapping when it has one, `none` when it
 * has no dataset yet, and `never` for what an entity says of all its things, which has no
 * dataset of its own and is worked out by formulas alone.
 */
export function PopulationFieldsTable({
  label,
  segments,
  attributes,
  relations = [],
  layer,
  reads,
  inheritedFrom,
}: {
  label: string
  segments: Had<PopulationSegmentField>[]
  attributes: Had<PopulationAttributeField>[]
  relations?: PopulationRelationField[]
  layer: SemanticLayer
  reads: PopulationMapping | 'none' | 'never'
  /** What a field that is inherited says after its ID. */
  inheritedFrom?: ReactNode
}) {
  const mapping = typeof reads === 'string' ? undefined : reads
  const segmentOf = new Map((mapping?.segments ?? []).map((each) => [each.field, each]))
  const columnOf = new Map((mapping?.attributes ?? []).map((each) => [each.field, each.column.name]))
  const one = (id: string) => <Link to={entityPath(id)}>{labelOf(layer.entities.find((each) => each.id === id) ?? { id })}</Link>
  const formula = (expression: string) => (
    <>
      formula <span className="mono">{expression}</span>
    </>
  )
  /** What stands where a field has neither a formula nor a column. */
  const nothing = reads === 'never' ? 'no formula yet' : reads === 'none' ? 'no formula, and no dataset yet' : 'no formula, and not read'

  const rows: FieldRow[] = [
    ...segments.map(({ field, isInherited }) => {
      const read = segmentOf.get(field.id)
      const from = [
        ...(field.expression ? [formula(field.expression)] : []),
        ...(read
          ? [
              <>
                column <span className="mono">{read.column.name}</span>, all members marked by{' '}
                {read.all === undefined ? 'an empty column' : <span className="mono">{read.all}</span>}
              </>,
            ]
          : []),
      ]
      return {
        ...field,
        origin: isInherited ? inheritedFrom : undefined,
        cells: [
          'Segment',
          <>
            {field.target !== undefined ? one(field.target) : kindWord(field.kind ?? 'text')}
            {field.values.length > 0 && <p className="column-comment">{field.values.join(', ')}</p>}
          </>,
          from.length === 0 ? none(nothing) : joined(from),
        ],
      }
    }),
    ...attributes.map(({ field, isInherited }) => ({
      ...field,
      origin: isInherited ? inheritedFrom : undefined,
      cells: [
        'Attribute',
        kindHeldWord(field.kind, field.forms),
        field.expression ? (
          formula(field.expression)
        ) : columnOf.has(field.id) ? (
          <>
            column <span className="mono">{columnOf.get(field.id)}</span>
          </>
        ) : (
          none(nothing)
        ),
      ],
    })),
    ...relations.map((field) => ({
      ...field,
      cells: [
        'Relation',
        field.forms.length === 0 ? (
          one(field.target)
        ) : (
          <>
            {formsWord(field.forms)} of {one(field.target)}
          </>
        ),
        none('not worked out or read yet'),
      ],
    })),
  ]

  return <FieldTable label={label} headings={['Type', 'Holds', 'From']} rows={rows} />
}
