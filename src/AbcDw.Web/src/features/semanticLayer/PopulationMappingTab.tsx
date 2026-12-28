import { useState } from 'react'
import { allLabelOf, labelOf, removePopulationMapping, type Population, type SemanticLayer } from '../../api/semantic'
import { PencilIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { fieldsOf } from './inherited'
import { datasetText } from './mapping'
import { PopulationMappingDialog } from './PopulationMappingDialog'
import { RemoveDialog } from './RemoveDialog'
import { kindHeldWord, kindWord } from './words'

/**
 * Where what a population says of its members is read: the dataset that holds it worked out,
 * the column of each segment with how a row about all members is marked, and the column of
 * each attribute field, with the ways to map it, to map it otherwise, and to take the mapping
 * away. A population that is not mapped says so, and what a mapping is.
 */
export function PopulationMappingTab({ population, layer }: { population: Population; layer: SemanticLayer }) {
  const [doing, setDoing] = useState<'map' | 'remove' | null>(null)
  const mapping = layer.populationMappings.find((each) => each.population === population.id)
  const segmentOf = new Map((mapping?.segments ?? []).map((each) => [each.field, each]))
  const columnOf = new Map((mapping?.attributes ?? []).map((each) => [each.field, each.column.name]))
  const entityLabel = (id: string) => labelOf(layer.entities.find((each) => each.id === id) ?? { id })
  // Every field the population has, the ones it has from its entity too, which say so.
  const { entity, segments, attributes } = fieldsOf(population, layer)
  const inherited = <span className="field-origin">from {entity ? allLabelOf(entity) : population.comprisedOf}</span>

  return (
    <div className="tab-content scroll">
      {mapping === undefined ? (
        <div className="panel fitted not-mapped">
          <p>
            <strong>{labelOf(population)} is not mapped yet.</strong> A mapping says which table or view holds what is
            said of the members already worked out, one row for each combination of segment values, and which column
            each field is read from. Until then nothing it says can be read.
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
                  <dd className="mono">{datasetText(mapping.dataset)}</dd>
                </div>
                <div>
                  <dt>Holds</dt>
                  <dd>
                    {mapping.segments.length === 0
                      ? 'One row, for all the members.'
                      : 'One row for each combination of segment values it answers for. A row is looked up, and nothing is added up.'}
                  </dd>
                </div>
              </dl>
            </div>
          </Section>

          <Section title="Segments">
            {segments.length === 0 ? (
              <p className="muted">The members are not told apart by anything.</p>
            ) : (
              <div className="panel">
                <table className="grid plain" aria-label="Columns of the segments">
                  <thead>
                    <tr>
                      {['Segment', 'Told apart by', 'Column', 'All members marked by'].map((heading) => (
                        <th key={heading} scope="col">
                          <span className="th-label">{heading}</span>
                        </th>
                      ))}
                    </tr>
                  </thead>
                  <tbody>
                    {segments.map(({ field, isInherited }) => {
                      const mapped = segmentOf.get(field.id)
                      return (
                        <tr key={field.id}>
                          <td>
                            <span className="mono">{field.id}</span>
                            {isInherited && inherited}
                          </td>
                          <td>{field.target !== undefined ? `Key of ${entityLabel(field.target)}` : kindWord(field.kind ?? 'text')}</td>
                          <td>{mapped ? <span className="mono">{mapped.column.name}</span> : <span className="null">not in the dataset</span>}</td>
                          <td>
                            {mapped === undefined ? (
                              ''
                            ) : mapped.all === undefined ? (
                              <span className="null">an empty column</span>
                            ) : (
                              <span className="mono">{mapped.all}</span>
                            )}
                          </td>
                        </tr>
                      )
                    })}
                  </tbody>
                </table>
              </div>
            )}
          </Section>

          <Section title="Attribute fields">
            {attributes.length === 0 ? (
              <p className="muted">Nothing is said of all the members.</p>
            ) : (
              <div className="panel">
                <table className="grid plain" aria-label="Columns of the attribute fields">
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
                    {attributes.map(({ field, isInherited }) => (
                      <tr key={field.id}>
                        <td>
                          <span className="mono">{field.id}</span>
                          {isInherited && inherited}
                        </td>
                        <td>{kindHeldWord(field.kind, field.forms)}</td>
                        <td>
                          {columnOf.has(field.id) ? (
                            <span className="mono">{columnOf.get(field.id)}</span>
                          ) : field.expression !== undefined ? (
                            <span className="null">worked out as {field.expression}</span>
                          ) : (
                            <span className="null">not read</span>
                          )}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </Section>
        </>
      )}

      {doing === 'map' && (
        <PopulationMappingDialog
          layer={layer}
          population={population}
          mapping={mapping}
          onClose={() => setDoing(null)}
          onSaved={() => setDoing(null)}
        />
      )}
      {doing === 'remove' && (
        <RemoveDialog
          title={`Remove the mapping of population ${population.id}`}
          confirmLabel="Remove mapping"
          remove={(why) => removePopulationMapping(population.id, why)}
          onClose={() => setDoing(null)}
          onRemoved={() => setDoing(null)}
        >
          <p>
            This takes away where the population is read from. The population stays as it is defined, the dataset
            stays as it is, and the history of the mapping stays. Until it is mapped again nothing it says can be read.
          </p>
        </RemoveDialog>
      )}
    </div>
  )
}
