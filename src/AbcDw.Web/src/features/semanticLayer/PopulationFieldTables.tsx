import { Link } from 'react-router'
import {
  singularLabelOf,
  type PopulationAttributeField,
  type PopulationSegmentField,
  type PopulationSubsetField,
  type SemanticLayer,
} from '../../api/semantic'
import { TrashIcon } from '../../components/icons'
import { inOrder } from './fieldOrder'
import { FieldTable, type FieldRow } from './FieldTable'
import { kindHeldWord, kindWord, populationPath } from './words'

// What a population says of all its entities together, as one table: each field says its type,
// what it holds, and the formula that works it out.

/** Something that is not there, said in its place. */
const none = (text: string) => <span className="null">{text}</span>

/**
 * The population fields of a population: its segments, its subsets, and its attributes, in
 * the order the population names for them.
 */
export function PopulationFieldsTable({
  label,
  segments,
  subsets,
  attributes,
  first,
  layer,
  onRemove,
}: {
  label: string
  segments: PopulationSegmentField[]
  subsets: PopulationSubsetField[]
  attributes: PopulationAttributeField[]
  /** The IDs of the fields in the order they are shown in. */
  first?: string[]
  layer: SemanticLayer
  /** Takes a field away. */
  onRemove: (id: string) => void
}) {
  // What a segment tells apart by, where that is an entity: its population, which the segment names by its singular ID.
  const one = (singularId: string) => {
    const led = layer.populations.find((each) => each.singularId === singularId)
    return led ? <Link to={populationPath(led.pluralId)}>{singularLabelOf(led)}</Link> : <span className="mono">{singularId}</span>
  }
  const formula = (expression: string | undefined) =>
    expression ? (
      <>
        formula <span className="mono">{expression}</span>
      </>
    ) : (
      none('no formula yet')
    )

  const byType: FieldRow[] = [
    ...segments.map((field) => ({
      ...field,
      cells: [
        'Segment',
        <>
          {field.target !== undefined ? one(field.target) : kindWord(field.kind ?? 'text')}
          {field.values.length > 0 && <p className="column-comment">{field.values.join(', ')}</p>}
        </>,
        formula(field.expression),
      ],
    })),
    // A subset holds some of the entities themselves, which its formula takes of whichever of them are asked.
    ...subsets.map((field) => ({
      ...field,
      cells: ['Subset', 'Some of them', formula(field.expression)],
    })),
    ...attributes.map((field) => ({
      ...field,
      cells: ['Attribute', kindHeldWord(field.kind, field.forms), formula(field.expression)],
    })),
  ]

  // The way to take a field away stands at the end of its row.
  return (
    <FieldTable
      label={label}
      headings={['Type', 'Holds', 'From', '']}
      rows={inOrder(byType, first).map((row) => ({
        ...row,
        cells: [
          ...row.cells,
          <button
            key="remove"
            type="button"
            className="icon-button for-change"
            aria-label={`Remove population field ${row.id}`}
            title="Remove it"
            onClick={() => onRemove(row.id)}
          >
            <TrashIcon />
          </button>,
        ],
      }))}
    />
  )
}
