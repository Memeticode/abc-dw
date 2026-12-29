import { Link } from 'react-router'
import { labelOf, type PopulationAttributeField, type PopulationSegmentField, type SemanticLayer } from '../../api/semantic'
import { TrashIcon } from '../../components/icons'
import { inOrder } from './fieldOrder'
import { FieldTable, type FieldRow } from './FieldTable'
import { entityPath, kindHeldWord, kindWord } from './words'

// What an entity says of all its things together, as one table: each field says its type, what
// it holds, and the formula that works it out.

/** Something that is not there, said in its place. */
const none = (text: string) => <span className="null">{text}</span>

/**
 * The population fields of an entity: its segments and its attributes, in the order the entity
 * names for them.
 */
export function PopulationFieldsTable({
  label,
  segments,
  attributes,
  first,
  layer,
  onRemove,
}: {
  label: string
  segments: PopulationSegmentField[]
  attributes: PopulationAttributeField[]
  /** The IDs of the fields in the order they are shown in. */
  first?: string[]
  layer: SemanticLayer
  /** Takes a field away. */
  onRemove: (id: string) => void
}) {
  const one = (id: string) => <Link to={entityPath(id)}>{labelOf(layer.entities.find((each) => each.id === id) ?? { id })}</Link>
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
