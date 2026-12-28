import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import {
  allLabelOf,
  getSemanticLayer,
  labelOf,
  removePopulation,
  semanticKeys,
  type Population,
  type SemanticLayer,
} from '../../api/semantic'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { PencilIcon, TrashIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { PopulationData } from './DataTabs'
import { saidFieldsOf } from './fieldOrder'
import { fieldsOf } from './inherited'
import { datasetText } from './mapping'
import { MembersTab } from './MembersTab'
import { PopulationFieldsTable } from './PopulationFieldTables'
import { PopulationDialog } from './PopulationDialog'
import { RemoveDialog } from './RemoveDialog'
import { SemanticHistory } from './SemanticHistory'
import { entityPath } from './words'

// The members themselves come first, then what the population is and says, what it says of them in numbers, and what was done.
const tabs = [
  { id: 'entities', label: 'Entities' },
  { id: 'definition', label: 'Definition' },
  { id: 'data', label: 'Data' },
  { id: 'history', label: 'History' },
] as const

/**
 * The population the address names. Its definition says what it is and where it comes from in
 * one place: its members, its dataset, and every field it has with the formula that works it
 * out or the column that holds it. The fields its entity says of all its things come first,
 * say that they come from there, and are changed there.
 */
export function PopulationDetail() {
  const { id = '' } = useParams()
  const layer = useQuery({ queryKey: semanticKeys.layer, queryFn: getSemanticLayer })

  if (layer.isPending) {
    return <Loading label="Loading the population…" />
  }

  if (layer.isError) {
    return (
      <div className="pad">
        <ErrorNote error={layer.error} onRetry={() => layer.refetch()} />
      </div>
    )
  }

  const population = layer.data.populations.find((each) => each.id === id)
  return population === undefined ? (
    <EmptyState title="There is no such population">
      Nothing is called <strong className="mono">{id}</strong>. It may have been removed. Pick another on the left.
    </EmptyState>
  ) : (
    <Loaded key={id} population={population} layer={layer.data} />
  )
}

function Loaded({ population, layer }: { population: Population; layer: SemanticLayer }) {
  const navigate = useNavigate()
  const [searchParams] = useSearchParams()
  // The view opens on the members. Where their entity names no dataset there are none to show, and it opens on the definition.
  const opensOn = layer.entityMappings.some((each) => each.entity === population.comprisedOf) ? 'entities' : 'definition'
  const tab = tabs.find((candidate) => candidate.id === searchParams.get('tab'))?.id ?? opensOn
  const [doing, setDoing] = useState<'change' | 'remove' | null>(null)

  const mapping = layer.populationMappings.find((each) => each.population === population.id)
  const isMapped = mapping !== undefined
  // Its entity is named in two ways: by what all its things are called together where the
  // population is said to be made of them, and by what one is called where one is meant.
  const { entity, segments, attributes } = fieldsOf(population, layer)
  const entityLabel = (id: string) => labelOf(layer.entities.find((each) => each.id === id) ?? { id })
  const allLabel = entity ? allLabelOf(entity) : population.comprisedOf
  const allLink = <Link to={entityPath(population.comprisedOf)}>{allLabel}</Link>
  const inheritedFrom = <>from {allLink}</>

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <h2>{labelOf(population)}</h2>
          <p className="muted">
            population: <span className="mono">{population.id}</span> · comprised of {allLink} ·{' '}
            {isMapped ? 'mapped to data' : 'not mapped yet'}
          </p>
        </div>
        <div className="detail-actions">
          <button type="button" className="button for-change" onClick={() => setDoing('change')}>
            <PencilIcon />
            Change
          </button>
          <button type="button" className="button danger for-change" onClick={() => setDoing('remove')}>
            <TrashIcon />
            Remove
          </button>
        </div>
      </header>

      <nav className="tabs" aria-label="Views of the population">
        {tabs.map((candidate) => (
          <Link
            key={candidate.id}
            to={{ search: candidate.id === opensOn ? '' : `?tab=${candidate.id}` }}
            className={candidate.id === tab ? 'active' : undefined}
            aria-current={candidate.id === tab ? 'page' : undefined}
          >
            {candidate.label}
          </Link>
        ))}
      </nav>

      {tab === 'definition' && (
        <div className="tab-content scroll">
          <div className="panel description-panel fitted">
            {population.description ? (
              <p className="described-text">{population.description}</p>
            ) : (
              <p className="muted">It has no description.</p>
            )}
          </div>

          <Section title="Members">
            <div className="panel pad">
              <dl className="values members">
                <div>
                  <dt>Comprised of</dt>
                  <dd>{allLink}</dd>
                </div>
                <div>
                  <dt>Condition</dt>
                  <dd>
                    {population.condition ? (
                      <span className="mono">{population.condition}</span>
                    ) : (
                      `Every ${entityLabel(population.comprisedOf)} is a member.`
                    )}
                  </dd>
                </div>
                <div>
                  <dt>Dataset</dt>
                  <dd>
                    {mapping === undefined ? (
                      <span className="muted">
                        None yet. Change names a table or view that holds what it says already worked out.
                      </span>
                    ) : (
                      <>
                        <span className="mono">{datasetText(mapping.dataset)}</span>
                        <span className="muted">
                          {mapping.segments.length === 0
                            ? ', which holds one row, for all the members'
                            : ', which holds one row for each combination of segment values it answers for'}
                        </span>
                      </>
                    )}
                  </dd>
                </div>
              </dl>
            </div>
          </Section>

          <Section title="Population Fields">
            <p className="muted">What it says of its members, and where each comes from.</p>
            {segments.length + attributes.length + population.relationFields.length === 0 ? (
              <p className="muted">Nothing is said of the members yet.</p>
            ) : (
              <PopulationFieldsTable
                label="Population fields"
                segments={segments}
                attributes={attributes}
                relations={population.relationFields}
                first={saidFieldsOf(entity?.universalPopulation).map((field) => field.id)}
                layer={layer}
                reads={mapping ?? 'none'}
                inheritedFrom={inheritedFrom}
              />
            )}
          </Section>
        </div>
      )}
      {tab === 'entities' &&
        (entity === undefined ? (
          <EmptyState title="Its entity is not there">Nothing is called {population.comprisedOf}.</EmptyState>
        ) : (
          <MembersTab
            entity={entity}
            layer={layer}
            source={{ population: population.id }}
            called={labelOf(population)}
            // What it has from its entity first, in the order the entity names, and then its own.
            fields={[
              ...saidFieldsOf(entity.universalPopulation),
              ...population.segmentFields.map((field) => ({ type: 'segment' as const, ...field })),
              ...population.attributeFields.map((field) => ({ type: 'attribute' as const, ...field })),
            ]}
          />
        ))}
      {tab === 'data' && <PopulationData population={population} layer={layer} />}
      {tab === 'history' && <SemanticHistory of="population" id={population.id} />}

      {doing === 'change' && (
        <PopulationDialog layer={layer} population={population} onClose={() => setDoing(null)} onSaved={() => setDoing(null)} />
      )}
      {doing === 'remove' && (
        <RemoveDialog
          title={`Remove population ${population.id}`}
          confirmLabel="Remove population"
          remove={(why) => removePopulation(population.id, why)}
          onClose={() => setDoing(null)}
          onRemoved={() => void navigate(entityPath(population.comprisedOf))}
        >
          <p>
            This takes the population out of the semantic layer, with where what it says is read from. The history of
            both stays. It cannot be removed while a field of an entity leads to it.
          </p>
        </RemoveDialog>
      )}
    </div>
  )
}
