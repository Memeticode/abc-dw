import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import {
  allLabelOf,
  getSemanticLayer,
  labelOf,
  removeEntity,
  saveEntity,
  semanticKeys,
  type Entity,
  type SemanticLayer,
} from '../../api/semantic'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { PencilIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { EntityDialog } from './EntityDialog'
import { entityFieldsOf, saidFieldsOf } from './fieldOrder'
import { FieldTable } from './FieldTable'
import { datasetText } from './mapping'
import { MembersTab } from './MembersTab'
import { PopulationFieldsTable } from './PopulationFieldTables'
import { PopulationDialog } from './PopulationDialog'
import { PopulationFieldDialog } from './PopulationFieldDialog'
import { RemoveDialog } from './RemoveDialog'
import { SemanticHistory } from './SemanticHistory'
import { entityPath, kindHeldWord, populationPath, semanticPath } from './words'

// The entities themselves come first, then what is said of them and where it comes from, and what was done.
const tabs = [
  { id: 'entities', label: 'Entities' },
  { id: 'definition', label: 'Definition' },
  { id: 'history', label: 'History' },
] as const

/**
 * The entity the address names. It is headed by what all its things are called together, and
 * opens on the entities themselves, read from its dataset. Its definition says what it is and
 * where it comes from in one place: the dataset, the entity fields with the column each is
 * read from and the dataset each relation is linked to, the population fields, which every
 * population of them has too, and the populations there are of them. The fields stand in the
 * order the entity names for them.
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
  const mapping = layer.entityMappings.find((each) => each.entity === entity.id)
  const isMapped = mapping !== undefined
  const columnOf = new Map((mapping?.core.fields ?? []).map((each) => [each.field, each.column.name]))
  // The view opens on the entities themselves. One that is not mapped has none to show yet,
  // and opens on its definition.
  const opensOn = isMapped ? 'entities' : 'definition'
  const tab = tabs.find((candidate) => candidate.id === searchParams.get('tab'))?.id ?? opensOn
  const [doing, setDoing] = useState<'change' | 'remove' | 'population' | 'populationField' | { removeField: string } | null>(null)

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
  // Where a field comes from: a column of the dataset, or that it is not read from one.
  const column = (name: string) => (
    <>
      column <span className="mono">{name}</span>
    </>
  )
  const notRead = (why: string) => <span className="null">{isMapped ? why : 'no dataset yet'}</span>
  // What a relation and a population field are linked to: the dataset of the entity at the other end.
  const linked = (id: string) => {
    const other = layer.entityMappings.find((each) => each.entity === id)
    const called = layer.entities.find((each) => each.id === id)
    return other ? (
      <>
        <span className="mono">{datasetText(other.core.dataset)}</span>, the dataset of {called ? allLabelOf(called) : id}
      </>
    ) : (
      <>the dataset of {called ? allLabelOf(called) : id}, which is not named yet</>
    )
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

          <Section title="Dataset">
            <div className="panel pad">
              {mapping === undefined ? (
                <p className="muted">
                  It is not read from a dataset yet, so its fields have no columns and there are no entities to show.
                  Change names the table or view that holds one row for each {labelOf(entity)}.
                </p>
              ) : (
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
              )}
            </div>
          </Section>

          <Section title="Entity Fields">
            <p className="muted">What is known of each {labelOf(entity)}, and where it comes from.</p>
            <FieldTable
              label="Entity fields"
              headings={['Type', 'Holds', 'From']}
              rows={entityFieldsOf(entity).map((field) => {
                if (field.type === 'attribute') {
                  return {
                    ...field,
                    isKey: keys.has(field.id),
                    origin: entity.representationField === field.id ? 'representation' : undefined,
                    cells: [
                      'Attribute',
                      kindHeldWord(field.kind, field.forms),
                      field.expression ? (
                        <>
                          formula <span className="mono">{field.expression}</span>
                        </>
                      ) : columnOf.has(field.id) ? (
                        column(columnOf.get(field.id)!)
                      ) : (
                        notRead(field.forms.length > 0 ? 'a list or a map is not read yet' : 'not read')
                      ),
                    ],
                  }
                }

                if (field.type === 'relation') {
                  return {
                    ...field,
                    isKey: keys.has(field.id),
                    cells: [
                      'Relation',
                      entityLink(field.target),
                      <>
                        {columnOf.has(field.id) ? column(columnOf.get(field.id)!) : notRead('not read')}
                        <p className="column-comment">linked to {linked(field.target)}</p>
                      </>,
                    ],
                  }
                }

                const of = layer.populations.find((each) => each.id === field.target)?.comprisedOf
                return {
                  ...field,
                  cells: [
                    'Population',
                    populationLink(field.target),
                    <>
                      linked to {of === undefined ? <span className="null">a population that is not there</span> : linked(of)}
                      <p className="column-comment">
                        each led back by its <span className="mono">{field.relation}</span>
                      </p>
                    </>,
                  ],
                }
              })}
            />
          </Section>

          <Section
            title="Population Fields"
            actions={
              <button
                type="button"
                className="button small for-change"
                aria-label="Add a population field"
                onClick={() => setDoing('populationField')}
              >
                <PlusIcon />
                New
              </button>
            }
          >
            <p className="muted">
              What is said of all of them together: its universal population. Every population of them has these fields
              too, worked out over its own members.
            </p>
            {all?.description && <p className="described-text">{all.description}</p>}
            {allSegments.length + allAttributes.length === 0 ? (
              <p className="muted">Nothing is said of all of them yet.</p>
            ) : (
              <PopulationFieldsTable
                label="Population fields"
                segments={allSegments}
                attributes={allAttributes}
                first={saidFieldsOf(all).map((field) => field.id)}
                layer={layer}
                reads="never"
                onRemove={(field) => setDoing({ removeField: field })}
              />
            )}
          </Section>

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
      {tab === 'entities' && (
        <MembersTab
          entity={entity}
          layer={layer}
          source={{ universalOf: entity.id }}
          called={entity.universalPopulation?.name}
          fields={saidFieldsOf(all)}
        />
      )}
      {tab === 'history' && <SemanticHistory of="entity" id={entity.id} />}

      {doing === 'change' && (
        <EntityDialog
          layer={layer}
          entity={entity}
          onClose={() => setDoing(null)}
          onSaved={() => {
            setDoing(null)
            // What the view opens on follows whether the entity names a dataset, which the form
            // can change. The view that was open stays open.
            void navigate({ search: `?tab=${tab}` }, { replace: true })
          }}
        />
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
      {doing === 'populationField' && (
        <PopulationFieldDialog layer={layer} entity={entity} onClose={() => setDoing(null)} onSaved={() => setDoing(null)} />
      )}
      {doing !== null && typeof doing === 'object' && (
        <RemoveDialog
          title={`Remove population field ${doing.removeField}`}
          confirmLabel="Remove field"
          remove={(why) =>
            saveEntity(
              {
                ...entity,
                universalPopulation: {
                  ...all,
                  segmentFields: (all?.segmentFields ?? []).filter((field) => field.id !== doing.removeField),
                  attributeFields: (all?.attributeFields ?? []).filter((field) => field.id !== doing.removeField),
                  // The order names only fields there are.
                  fieldOrder: all?.fieldOrder?.filter((field) => field !== doing.removeField),
                },
              },
              // Where the entity is read from is said again as it is, so that it stays.
              mapping ?? null,
              why,
            )
          }
          onClose={() => setDoing(null)}
          onRemoved={() => setDoing(null)}
        >
          <p>
            This takes the field away from {allLabelOf(entity)} and from every population of them. It cannot be removed
            while something of the semantic layer reads it, such as the dataset of a population. A report that reads it
            stops holding, and says so.
          </p>
        </RemoveDialog>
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
            This takes the entity out of the semantic layer, with where it is read from. The history of both stays. It
            cannot be removed while a population is comprised of it or another definition leads to it.
          </p>
        </RemoveDialog>
      )}
    </div>
  )
}
