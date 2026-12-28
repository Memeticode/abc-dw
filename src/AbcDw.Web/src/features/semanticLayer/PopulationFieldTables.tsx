import type { ReactNode } from 'react'
import { Link } from 'react-router'
import {
  labelOf,
  type PopulationAttributeField,
  type PopulationSegmentField,
  type SemanticLayer,
} from '../../api/semantic'
import { FieldTable } from './FieldTable'
import type { Had } from './inherited'
import { entityPath, kindHeldWord, kindWord } from './words'

// The segments and the attributes of a population as tables: those an entity says of all its
// things, on the page of the entity, and those a population has, on its own page, where the
// ones it has from its entity say so.

/** How a field is worked out, or that it is read from a mapping. */
const worked = (expression: string | undefined) =>
  expression ? <span className="mono">{expression}</span> : <span className="null">read from a mapping</span>

/** The segments: what each tells the members apart by, how it is worked out, and its values when they are listed. */
export function SegmentTable({
  label,
  fields,
  layer,
  inheritedFrom,
}: {
  label: string
  fields: Had<PopulationSegmentField>[]
  layer: SemanticLayer
  /** What a field that is inherited says after its ID. */
  inheritedFrom?: ReactNode
}) {
  const one = (id: string) => (
    <>
      One of <Link to={entityPath(id)}>{labelOf(layer.entities.find((each) => each.id === id) ?? { id })}</Link>
    </>
  )
  return (
    <FieldTable
      label={label}
      headings={['Told apart by', 'Worked out as', 'Values']}
      rows={fields.map(({ field, isInherited }) => ({
        ...field,
        origin: isInherited ? inheritedFrom : undefined,
        cells: [
          field.target !== undefined ? one(field.target) : kindWord(field.kind ?? 'text'),
          worked(field.expression),
          field.values.length === 0 ? <span className="null">not listed</span> : field.values.join(', '),
        ],
      }))}
    />
  )
}

/** The attributes: what each holds, and how it is worked out. */
export function AttributeTable({
  label,
  fields,
  inheritedFrom,
}: {
  label: string
  fields: Had<PopulationAttributeField>[]
  /** What a field that is inherited says after its ID. */
  inheritedFrom?: ReactNode
}) {
  return (
    <FieldTable
      label={label}
      headings={['Holds', 'Worked out as']}
      rows={fields.map(({ field, isInherited }) => ({
        ...field,
        origin: isInherited ? inheritedFrom : undefined,
        cells: [kindHeldWord(field.kind, field.forms), worked(field.expression)],
      }))}
    />
  )
}
