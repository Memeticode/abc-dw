import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import {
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
import { PopulationDialog } from './PopulationDialog'
import { PopulationMappingTab } from './PopulationMappingTab'
import { RemoveDialog } from './RemoveDialog'
import { SemanticHistory } from './SemanticHistory'
import { entityPath, formsWord, kindHeldWord, kindWord } from './words'

// The definition comes first and is what the view opens on: it says what the rest is about.
const tabs = [
  { id: 'definition', label: 'Definition' },
  { id: 'mapping', label: 'Mapping' },
  { id: 'data', label: 'Data' },
  { id: 'history', label: 'History' },
] as const

/** The population the address names. */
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

/** How a field is worked out, or that it is read from a mapping. */
const worked = (expression: string | undefined) =>
  expression ? <span className="mono">{expression}</span> : <span className="null">read from a mapping</span>

function Loaded({ population, layer }: { population: Population; layer: SemanticLayer }) {
  const navigate = useNavigate()
  const [searchParams] = useSearchParams()
  const tab = tabs.find((candidate) => candidate.id === searchParams.get('tab'))?.id ?? 'definition'
  const [doing, setDoing] = useState<'change' | 'remove' | null>(null)

  const isMapped = layer.populationMappings.some((each) => each.population === population.id)
  const entityLabel = (id: string) => labelOf(layer.entities.find((each) => each.id === id) ?? { id })
  const entityLink = (id: string) => <Link to={entityPath(id)}>{entityLabel(id)}</Link>

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <h2>{labelOf(population)}</h2>
          <p className="muted">
            population: <span className="mono">{population.id}</span> · comprised of {entityLink(population.comprisedOf)} ·{' '}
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
                  <dd>{entityLink(population.comprisedOf)}</dd>
                </div>
                <div>
                  <dt>Condition</dt>
                  <dd>
                    {population.condition ? (
                      <span className="mono">{population.condition}</span>
                    ) : (
                      `Every one of ${entityLabel(population.comprisedOf)} is a member.`
                    )}
                  </dd>
                </div>
              </dl>
            </div>
          </Section>

          <Section title="Segment fields">
            {population.segmentFields.length === 0 ? (
              <p className="muted">The members are not told apart by anything.</p>
            ) : (
              <FieldTable
                label="Segment fields"
                headings={['Told apart by', 'Worked out as', 'Values']}
                rows={population.segmentFields.map((field) => ({
                  ...field,
                  cells: [
                    field.target !== undefined ? <>One of {entityLink(field.target)}</> : kindWord(field.kind ?? 'text'),
                    worked(field.expression),
                    field.values.length === 0 ? <span className="null">not listed</span> : field.values.join(', '),
                  ],
                }))}
              />
            )}
          </Section>

          <Section title="Attribute fields">
            {population.attributeFields.length === 0 ? (
              <p className="muted">Nothing is said of all the members.</p>
            ) : (
              <FieldTable
                label="Attribute fields"
                headings={['Holds', 'Worked out as']}
                rows={population.attributeFields.map((field) => ({
                  ...field,
                  cells: [kindHeldWord(field.kind, field.forms), worked(field.expression)],
                }))}
              />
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
