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
import { FieldTable } from './FieldTable'
import { fieldsOf } from './inherited'
import { AttributeTable, SegmentTable } from './PopulationFieldTables'
import { PopulationDialog } from './PopulationDialog'
import { PopulationMappingTab } from './PopulationMappingTab'
import { RemoveDialog } from './RemoveDialog'
import { SemanticHistory } from './SemanticHistory'
import { entityPath, formsWord } from './words'

// The definition comes first and is what the view opens on: it says what the rest is about.
const tabs = [
  { id: 'definition', label: 'Definition' },
  { id: 'mapping', label: 'Mapping' },
  { id: 'data', label: 'Data' },
  { id: 'history', label: 'History' },
] as const

/**
 * The population the address names. It shows every field the population has: the segments and
 * attributes its entity says of all its things, which say where they come from and are changed
 * there, and then its own.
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
  const tab = tabs.find((candidate) => candidate.id === searchParams.get('tab'))?.id ?? 'definition'
  const [doing, setDoing] = useState<'change' | 'remove' | null>(null)

  const isMapped = layer.populationMappings.some((each) => each.population === population.id)
  // Its entity is named in two ways: by what all its things are called together where the
  // population is said to be made of them, and by what one is called where one is meant.
  const { entity, segments, attributes } = fieldsOf(population, layer)
  const entityLabel = (id: string) => labelOf(layer.entities.find((each) => each.id === id) ?? { id })
  const entityLink = (id: string) => <Link to={entityPath(id)}>{entityLabel(id)}</Link>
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
            to={{ search: candidate.id === 'definition' ? '' : `?tab=${candidate.id}` }}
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
              </dl>
            </div>
          </Section>

          <Section title="Segment fields">
            {segments.length === 0 ? (
              <p className="muted">The members are not told apart by anything.</p>
            ) : (
              <SegmentTable label="Segment fields" fields={segments} layer={layer} inheritedFrom={inheritedFrom} />
            )}
          </Section>

          <Section title="Attribute fields">
            {attributes.length === 0 ? (
              <p className="muted">Nothing is said of all the members.</p>
            ) : (
              <AttributeTable label="Attribute fields" fields={attributes} inheritedFrom={inheritedFrom} />
            )}
          </Section>

          <Section title="Relation fields">
            {population.relationFields.length === 0 ? (
              <p className="muted">No things are said of all the members.</p>
            ) : (
              <FieldTable
                label="Relation fields"
                headings={['Holds']}
                rows={population.relationFields.map((field) => ({
                  ...field,
                  cells: [
                    <>
                      {field.forms.length === 0 ? 'One' : formsWord(field.forms)} of {entityLink(field.target)}
                    </>,
                  ],
                }))}
              />
            )}
          </Section>
        </div>
      )}
      {tab === 'mapping' && <PopulationMappingTab population={population} layer={layer} />}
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
            This takes the population out of the semantic layer. Its history stays. It cannot be removed while a field
            of an entity leads to it, or it has a mapping.
          </p>
        </RemoveDialog>
      )}
    </div>
  )
}
