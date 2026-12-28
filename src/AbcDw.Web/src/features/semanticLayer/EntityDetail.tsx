import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import {
  allLabelOf,
  getSemanticLayer,
  labelOf,
  removeEntity,
  semanticKeys,
  type Entity,
  type SemanticLayer,
} from '../../api/semantic'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { PencilIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { EntityData } from './DataTabs'
import { EntityDialog } from './EntityDialog'
import { EntityMappingTab } from './EntityMappingTab'
import { FieldTable } from './FieldTable'
import { allOfThem } from './inherited'
import { AttributeTable, SegmentTable } from './PopulationFieldTables'
import { PopulationDialog } from './PopulationDialog'
import { RemoveDialog } from './RemoveDialog'
import { SemanticHistory } from './SemanticHistory'
import { entityPath, kindHeldWord, populationPath, semanticPath } from './words'

// The entities themselves come first, then what is said of them, where they are read, and what was done.
const tabs = [
  { id: 'entities', label: 'Entities' },
  { id: 'definition', label: 'Definition' },
  { id: 'mapping', label: 'Mapping' },
  { id: 'history', label: 'History' },
] as const

/**
 * The entity the address names. It is headed by what all its things are called together, and
 * opens on the entities themselves, read through its mapping. Its definition says three
 * things: what is known of each one, what is said of all of them together, which every
 * population of them has too, and the populations there are of them.
 */
export function EntityDetail() {
  const { id = '' } = useParams()
  const layer = useQuery({ queryKey: semanticKeys.layer, queryFn: getSemanticLayer })

  if (layer.isPending) {
    return <Loading label="Loading the entity…" />
  }

  if (layer.isError) {
    return (
      <div className="pad">
        <ErrorNote error={layer.error} onRetry={() => layer.refetch()} />
      </div>
    )
  }

  const entity = layer.data.entities.find((each) => each.id === id)
  return entity === undefined ? (
    <EmptyState title="There is no such entity">
      Nothing is called <strong className="mono">{id}</strong>. It may have been removed. Pick another on the left.
    </EmptyState>
  ) : (
    <Loaded key={id} entity={entity} layer={layer.data} />
  )
}

function Loaded({ entity, layer }: { entity: Entity; layer: SemanticLayer }) {
  const navigate = useNavigate()
  const [searchParams] = useSearchParams()
  const isMapped = layer.entityMappings.some((each) => each.entity === entity.id)
  // The view opens on the entities themselves. One that is not mapped has none to show yet,
  // and opens on its definition.
  const opensOn = isMapped ? 'entities' : 'definition'
  const tab = tabs.find((candidate) => candidate.id === searchParams.get('tab'))?.id ?? opensOn
  const [doing, setDoing] = useState<'change' | 'remove' | 'population' | null>(null)

  const mapped = new Set(layer.populationMappings.map((each) => each.population))
  const populations = layer.populations.filter((population) => population.comprisedOf === entity.id)
  const keys = new Set(entity.keyFields)
  // What the entity says of all its things together. None of it is inherited here: it is where it is declared.
  const all = entity.universalPopulation
  const allSegments = (all?.segmentFields ?? []).map((field) => ({ field, isInherited: false }))
  const allAttributes = (all?.attributeFields ?? []).map((field) => ({ field, isInherited: false }))
  const entityLink = (id: string) => {
    const target = layer.entities.find((each) => each.id === id)
    return <Link to={entityPath(id)}>{target ? labelOf(target) : id}</Link>
  }
  const populationLink = (id: string) => {
    const target = layer.populations.find((each) => each.id === id)
    return <Link to={populationPath(id)}>{target ? labelOf(target) : id}</Link>
  }

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <h2>{allLabelOf(entity)}</h2>
          <p className="muted">
            entity: <span className="mono">{entity.id}</span>
            {all?.name !== undefined && <> · each one: {labelOf(entity)}</>} · {isMapped ? 'mapped to data' : 'not mapped yet'}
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

      <nav className="tabs" aria-label="Views of the entity">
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
            {entity.description ? (
              <p className="described-text">{entity.description}</p>
            ) : (
              <p className="muted">It has no description.</p>
            )}
          </div>

          <section className="definition-group" aria-label={`Each ${labelOf(entity)}`}>
            <header>
              <h3>Each {labelOf(entity)}</h3>
              <p className="muted">What is known of one of them.</p>
            </header>

            <Section sub title="Attribute fields">
              {entity.attributeFields.length === 0 ? (
                <p className="muted">No field holds a value.</p>
              ) : (
                <FieldTable
                  label="Attribute fields"
                  headings={['Holds']}
                  rows={entity.attributeFields.map((field) => ({
                    ...field,
                    isKey: keys.has(field.id),
                    cells: [kindHeldWord(field.kind, field.forms)],
                  }))}
                />
              )}
            </Section>

            <Section sub title="Relation fields">
              {entity.relationFields.length === 0 ? (
                <p className="muted">No field leads to another entity.</p>
              ) : (
                <FieldTable
                  label="Relation fields"
                  headings={['Leads to']}
                  rows={entity.relationFields.map((field) => ({
                    ...field,
                    isKey: keys.has(field.id),
                    cells: [<>One of {entityLink(field.target)}</>],
                  }))}
                />
              )}
            </Section>

            <Section sub title="Population fields">
              {entity.populationFields.length === 0 ? (
                <p className="muted">No field leads to a population.</p>
              ) : (
                <FieldTable
                  label="Population fields"
                  headings={['Leads to', 'Led back by']}
                  rows={entity.populationFields.map((field) => ({
                    ...field,
                    cells: [<>Many: {populationLink(field.target)}</>, <span key="back" className="mono">{field.relation}</span>],
                  }))}
                />
              )}
            </Section>
          </section>

          <section className="definition-group" aria-label={allOfThem(entity)}>
            <header>
              <h3>{allOfThem(entity)}</h3>
              <p className="muted">
                What is said of them together: its universal population. Every population of them has these fields too,
                worked out over its own members.
              </p>
              {all?.description && <p className="described-text">{all.description}</p>}
            </header>

            <Section sub title="Segment fields">
              {allSegments.length === 0 ? (
                <p className="muted">They are not told apart by anything yet.</p>
              ) : (
                <SegmentTable label="Segment fields of all of them" fields={allSegments} layer={layer} />
              )}
            </Section>

            <Section sub title="Attribute fields">
              {allAttributes.length === 0 ? (
                <p className="muted">Nothing is said of them together yet.</p>
              ) : (
                <AttributeTable label="Attribute fields of all of them" fields={allAttributes} />
              )}
            </Section>
          </section>

          <Section
            title="Populations"
            actions={
              <button
                type="button"
                className="button small for-change"
                aria-label="Define a population of it"
                onClick={() => setDoing('population')}
              >
                <PlusIcon />
                New
              </button>
            }
          >
            {populations.length === 0 ? (
              <p className="muted">No population is comprised of it yet.</p>
            ) : (
              <FieldTable
                label="Populations"
                headings={['Members', 'Data']}
                rows={populations.map((population) => ({
                  id: population.id,
                  name: population.name,
                  description: population.description,
                  cells: [
                    population.condition ? (
                      <span className="mono">{population.condition}</span>
                    ) : (
                      'Every one'
                    ),
                    <>
                      <Link to={populationPath(population.id)}>Open</Link> ·{' '}
                      {mapped.has(population.id) ? 'mapped' : 'not mapped yet'}
                    </>,
                  ],
                }))}
              />
            )}
          </Section>
        </div>
      )}
      {tab === 'mapping' && <EntityMappingTab entity={entity} layer={layer} />}
      {tab === 'entities' && <EntityData entity={entity} layer={layer} />}
      {tab === 'history' && <SemanticHistory of="entity" id={entity.id} />}

      {doing === 'change' && (
        <EntityDialog layer={layer} entity={entity} onClose={() => setDoing(null)} onSaved={() => setDoing(null)} />
      )}
      {doing === 'population' && (
        <PopulationDialog
          layer={layer}
          comprisedOf={entity.id}
          onClose={() => setDoing(null)}
          onSaved={(id) => {
            setDoing(null)
            void navigate(populationPath(id))
          }}
        />
      )}
      {doing === 'remove' && (
        <RemoveDialog
          title={`Remove entity ${entity.id}`}
          confirmLabel="Remove entity"
          remove={(why) => removeEntity(entity.id, why)}
          onClose={() => setDoing(null)}
          onRemoved={() => void navigate(semanticPath)}
        >
          <p>
            This takes the entity out of the semantic layer. Its history stays. It cannot be removed while a population
            is comprised of it, another definition leads to it, or it has a mapping.
          </p>
        </RemoveDialog>
      )}
    </div>
  )
}
