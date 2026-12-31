import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import {
  getSemanticLayer,
  pluralLabelOf,
  removePopulation,
  savePopulation,
  semanticKeys,
  singularLabelOf,
  type Population,
  type SemanticLayer,
} from '../../api/semantic'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { PencilIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { entityFieldsOf, saidFieldsOf } from './fieldOrder'
import { FieldTable } from './FieldTable'
import { datasetText } from './mapping'
import { MembersTab } from './MembersTab'
import { PopulationDialog } from './PopulationDialog'
import { PopulationFieldsTable } from './PopulationFieldTables'
import { PopulationFieldDialog } from './PopulationFieldDialog'
import { RemoveDialog } from './RemoveDialog'
import { SemanticHistory } from './SemanticHistory'
import { kindHeldWord, populationPath, semanticPath } from './words'

// The entities themselves come first, then what is said of them and where it comes from, and what was done.
const tabs = [
  { id: 'entities', label: 'Entities' },
  { id: 'definition', label: 'Definition' },
  { id: 'history', label: 'History' },
] as const

/**
 * The population the address names, by its plural ID. It is headed by what all its entities
 * are called together, and opens on the entities themselves, read from its dataset. Its
 * definition says what it is and where it comes from in one place: the dataset, the entity
 * fields with the column each is read from and the dataset each relation is linked to, and
 * the population fields, which are what is said of all of them together: its segments, its
 * subsets, and its attributes. The fields stand in the order the population names for them.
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

  const population = layer.data.populations.find((each) => each.pluralId === id)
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
  const mapping = layer.populationMappings.find((each) => each.population === population.pluralId)
  const isMapped = mapping !== undefined
  const columnOf = new Map((mapping?.core.fields ?? []).map((each) => [each.field, each.column.name]))
  // The view opens on the entities themselves. A population that is not mapped has none to
  // show yet, and opens on its definition.
  const opensOn = isMapped ? 'entities' : 'definition'
  const tab = tabs.find((candidate) => candidate.id === searchParams.get('tab'))?.id ?? opensOn
  const [doing, setDoing] = useState<'change' | 'remove' | 'populationField' | { removeField: string } | null>(null)

  const keys = new Set(population.keyFields)
  // What the population says of all its entities together.
  const said = saidFieldsOf(population)
  // A relation field names the population it leads to by its singular ID, and a population field by its plural ID.
  const ledToOne = (singularId: string) => layer.populations.find((each) => each.singularId === singularId)
  const ledToMany = (pluralId: string) => layer.populations.find((each) => each.pluralId === pluralId)
  // Where a field comes from: a column of the dataset, or that it is not read from one.
  const column = (name: string) => (
    <>
      column <span className="mono">{name}</span>
    </>
  )
  const notRead = (why: string) => <span className="null">{isMapped ? why : 'no dataset yet'}</span>
  // What a relation and a population field are linked to: the dataset of the population at the other end.
  const linked = (other: Population | undefined, id: string) => {
    const read = other && layer.populationMappings.find((each) => each.population === other.pluralId)
    const called = other ? pluralLabelOf(other) : id
    return read ? (
      <>
        <span className="mono">{datasetText(read.core.dataset)}</span>, the dataset of {called}
      </>
    ) : (
      <>the dataset of {called}, which is not named yet</>
    )
  }

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <h2>{pluralLabelOf(population)}</h2>
          <p className="muted">
            population: <span className="mono">{population.pluralId}</span> · entity:{' '}
            <span className="mono">{population.singularId}</span>
            {population.singularName !== undefined && <> ({population.singularName})</>} ·{' '}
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

          <Section title="Dataset">
            <div className="panel pad">
              {mapping === undefined ? (
                <p className="muted">
                  It is not read from a dataset yet, so its fields have no columns and there are no entities to show.
                  Change names the table or view that holds one row for each {singularLabelOf(population)}.
                </p>
              ) : (
                <dl className="values members">
                  <div>
                    <dt>Read from</dt>
                    <dd className="mono">{datasetText(mapping.core.dataset)}</dd>
                  </div>
                  <div>
                    <dt>Holds</dt>
                    <dd>One row for each {singularLabelOf(population)}.</dd>
                  </div>
                </dl>
              )}
            </div>
          </Section>

          <Section title="Entity Fields">
            <p className="muted">What is known of each {singularLabelOf(population)}, and where it comes from.</p>
            <FieldTable
              label="Entity fields"
              headings={['Type', 'Holds', 'From']}
              rows={entityFieldsOf(population).map((field) => {
                if (field.type === 'attribute') {
                  return {
                    ...field,
                    isKey: keys.has(field.id),
                    origin: population.representationField === field.id ? 'representation' : undefined,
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
                  // One entity of a population, which the field names by its singular ID.
                  const one = ledToOne(field.target)
                  return {
                    ...field,
                    isKey: keys.has(field.id),
                    cells: [
                      'Relation',
                      one ? <Link to={populationPath(one.pluralId)}>{singularLabelOf(one)}</Link> : <span className="mono">{field.target}</span>,
                      <>
                        {columnOf.has(field.id) ? column(columnOf.get(field.id)!) : notRead('not read')}
                        <p className="column-comment">linked to {linked(one, field.target)}</p>
                      </>,
                    ],
                  }
                }

                // Many entities of a population, which the field names by its plural ID: all that lead back, or what a
                // formula takes of another such field.
                const many = ledToMany(field.target)
                return {
                  ...field,
                  cells: [
                    'Population',
                    many ? <Link to={populationPath(many.pluralId)}>{pluralLabelOf(many)}</Link> : <span className="mono">{field.target}</span>,
                    field.expression !== undefined ? (
                      <>
                        formula <span className="mono">{field.expression}</span>
                      </>
                    ) : (
                      <>
                        linked to {linked(many, field.target)}
                        <p className="column-comment">
                          each led back by its <span className="mono">{field.relation}</span>
                        </p>
                      </>
                    ),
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
              What is said of all of them together: what they are told apart by, some of them, and what they come to.
              Each is worked out over whichever of them are asked: all of them, those of a row, or those a filter lets
              in.
            </p>
            {said.length === 0 ? (
              <p className="muted">Nothing is said of all of them yet.</p>
            ) : (
              <PopulationFieldsTable
                label="Population fields"
                segments={population.populationSegmentFields}
                subsets={population.populationSubsetFields ?? []}
                attributes={population.populationAttributeFields}
                first={said.map((field) => field.id)}
                layer={layer}
                onRemove={(field) => setDoing({ removeField: field })}
              />
            )}
          </Section>
        </div>
      )}
      {tab === 'entities' && (
        <MembersTab
          population={population}
          layer={layer}
          source={{ population: population.pluralId }}
          called={population.pluralName}
          fields={said}
        />
      )}
      {tab === 'history' && <SemanticHistory id={population.pluralId} />}

      {doing === 'change' && (
        <PopulationDialog
          layer={layer}
          population={population}
          onClose={() => setDoing(null)}
          onSaved={() => {
            setDoing(null)
            // What the view opens on follows whether the population names a dataset, which the
            // form can change. The view that was open stays open.
            void navigate({ search: `?tab=${tab}` }, { replace: true })
          }}
        />
      )}
      {doing === 'populationField' && (
        <PopulationFieldDialog layer={layer} population={population} onClose={() => setDoing(null)} onSaved={() => setDoing(null)} />
      )}
      {doing !== null && typeof doing === 'object' && (
        <RemoveDialog
          title={`Remove population field ${doing.removeField}`}
          confirmLabel="Remove field"
          remove={(why) =>
            savePopulation(
              {
                ...population,
                populationSegmentFields: population.populationSegmentFields.filter((field) => field.id !== doing.removeField),
                // The list is left out where no subset is left, as it is for a population that never had one.
                populationSubsetFields: population.populationSubsetFields?.some((field) => field.id !== doing.removeField)
                  ? population.populationSubsetFields.filter((field) => field.id !== doing.removeField)
                  : undefined,
                populationAttributeFields: population.populationAttributeFields.filter((field) => field.id !== doing.removeField),
                // The order names only fields there are.
                populationFieldOrder: population.populationFieldOrder?.filter((field) => field !== doing.removeField),
              },
              // Where the population is read from is said again as it is, so that it stays.
              mapping ?? null,
              why,
            )
          }
          onClose={() => setDoing(null)}
          onRemoved={() => setDoing(null)}
        >
          <p>
            This takes the field away from {pluralLabelOf(population)}. It cannot be removed while something of the
            semantic layer reads it, such as a field of another population that is worked out from it. A report that
            reads it stops holding, and says so.
          </p>
        </RemoveDialog>
      )}
      {doing === 'remove' && (
        <RemoveDialog
          title={`Remove population ${population.pluralId}`}
          confirmLabel="Remove population"
          remove={(why) => removePopulation(population.pluralId, why)}
          onClose={() => setDoing(null)}
          onRemoved={() => void navigate(semanticPath)}
        >
          <p>
            This takes the population out of the semantic layer, with where it is read from. The history of both stays.
            It cannot be removed while a field of another population leads to it.
          </p>
        </RemoveDialog>
      )}
    </div>
  )
}
