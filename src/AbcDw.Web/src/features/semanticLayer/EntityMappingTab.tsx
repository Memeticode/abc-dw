import { useState } from 'react'
import { labelOf, removeEntityMapping, type Entity, type SemanticLayer } from '../../api/semantic'
import { KeyIcon, PencilIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { EntityMappingDialog } from './EntityMappingDialog'
import { datasetText } from './mapping'
import { RemoveDialog } from './RemoveDialog'
import { kindHeldWord } from './words'

/**
 * Where the things of an entity are read: the dataset that holds one row for each, and the
 * column of each of its fields, with the ways to map it, to map it otherwise, and to take the
 * mapping away. An entity that is not mapped says so, and what a mapping is.
 */
export function EntityMappingTab({ entity, layer }: { entity: Entity; layer: SemanticLayer }) {
  const [doing, setDoing] = useState<'map' | 'remove' | null>(null)
  const mapping = layer.entityMappings.find((each) => each.entity === entity.id)
  const columnOf = new Map((mapping?.core.fields ?? []).map((each) => [each.field, each.column.name]))
  const keys = new Set(entity.keyFields)
  const entityLabel = (id: string) => labelOf(layer.entities.find((each) => each.id === id) ?? { id })

  const fields = [
    ...entity.attributeFields.map((field) => ({ id: field.id, holds: kindHeldWord(field.kind, field.forms), follows: null })),
    ...entity.relationFields.map((field) => ({ id: field.id, holds: `Key of ${entityLabel(field.target)}`, follows: null })),
    // A field that leads to a population is never read: it follows from the relation field on the other side.
    ...entity.populationFields.map((field) => ({ id: field.id, holds: 'Many', follows: field.relation })),
  ]

  return (
    <div className="tab-content scroll">
      {mapping === undefined ? (
        <div className="panel fitted not-mapped">
          <p>
            <strong>{labelOf(entity)} is not mapped yet.</strong> A mapping says which table or view holds one row for
            each, and which column each field is read from. Until then its things cannot be read.
          </p>
          <button type="button" className="button primary for-change" onClick={() => setDoing('map')}>
            <PlusIcon />
            Map it to a dataset
          </button>
        </div>
      ) : (
        <>
          <Section
            title="Dataset"
            actions={
              <>
                <button type="button" className="button small for-change" onClick={() => setDoing('map')}>
                  <PencilIcon />
                  Change mapping
                </button>
                <button type="button" className="button small danger for-change" onClick={() => setDoing('remove')}>
                  <TrashIcon />
                  Remove mapping
                </button>
              </>
            }
          >
            <div className="panel pad">
              <dl className="values members">
                <div>
                  <dt>Read from</dt>
                  <dd className="mono">{datasetText(mapping.core.dataset)}</dd>
                </div>
                <div>
                  <dt>Holds</dt>
                  <dd>One row for each {labelOf(entity)}.</dd>
                </div>
              </dl>
            </div>
          </Section>

          <Section title="Fields">
            <div className="panel">
              <table className="grid plain" aria-label="Columns of the fields">
                <thead>
                  <tr>
                    {['Field', 'Holds', 'Column'].map((heading) => (
                      <th key={heading} scope="col">
                        <span className="th-label">{heading}</span>
                      </th>
                    ))}
                  </tr>
                </thead>
                <tbody>
                  {fields.map((field) => (
                    <tr key={field.id}>
                      <td className="mono">
                        {keys.has(field.id) && <KeyIcon />} {field.id}
                      </td>
                      <td>{field.holds}</td>
                      <td>
                        {field.follows !== null ? (
                          <span className="null">follows from {field.follows} on the other side</span>
                        ) : columnOf.has(field.id) ? (
                          <span className="mono">{columnOf.get(field.id)}</span>
                        ) : (
                          <span className="null">not read</span>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </Section>
        </>
      )}

      {doing === 'map' && (
        <EntityMappingDialog
          layer={layer}
          entity={entity}
          mapping={mapping}
          onClose={() => setDoing(null)}
          onSaved={() => setDoing(null)}
        />
      )}
      {doing === 'remove' && (
        <RemoveDialog
          title={`Remove the mapping of entity ${entity.id}`}
          confirmLabel="Remove mapping"
          remove={(why) => removeEntityMapping(entity.id, why)}
          onClose={() => setDoing(null)}
          onRemoved={() => setDoing(null)}
        >
          <p>
            This takes away where the entity is read from. The entity stays as it is defined, the dataset stays as it
            is, and the history of the mapping stays. Until it is mapped again its things cannot be read.
          </p>
        </RemoveDialog>
      )}
    </div>
  )
}
