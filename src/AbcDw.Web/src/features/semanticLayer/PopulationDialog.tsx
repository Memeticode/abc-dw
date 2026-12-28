import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import {
  allLabelOf,
  labelOf,
  savePopulation,
  semanticKeys,
  type Population,
  type SemanticLayer,
} from '../../api/semantic'
import { getReadable, transformationKeys } from '../../api/transformations'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { draftOfPopulation, populationMappingOf, populationOf, type InheritedColumn, type PopulationDraft } from './drafts'
import { AttributeDrafts, RelationDrafts, SegmentDrafts, type Choice } from './FieldDrafts'
import { FormulaHelp } from './FormulaHelp'
import { datasetText, likelyColumn, readablesOf } from './mapping'
import { ColumnChoice, DatasetField, MappingTable } from './MappingFields'
import { kindHeldWord, kindWord } from './words'

/**
 * The form that defines a population: a new one, or the one given, whose ID then stays. It
 * holds what the population says and where that is read from as one: beside each field the
 * formula that works it out, typed as a line of text, or the column of the dataset that holds
 * it worked out. A population can be defined with no dataset. The two are saved as one
 * change. Whether what was filled in holds together is for the server to say, in its own
 * words, and the form stays open with them until it does.
 */
export function PopulationDialog({
  layer,
  population,
  comprisedOf,
  onClose,
  onSaved,
}: {
  layer: SemanticLayer
  /** The population to change. Left out, a new one is defined. */
  population?: Population
  /** For a new one, the ID of the entity it was started from. */
  comprisedOf?: string
  onClose: () => void
  /** Called with the ID of the population once it has been saved. */
  onSaved: (id: string) => void
}) {
  const formId = useId()
  const queryClient = useQueryClient()
  const mapping = population && layer.populationMappings.find((each) => each.population === population.id)
  const [draft, setDraft] = useState<PopulationDraft>(() => draftOfPopulation(population, comprisedOf, mapping))
  const [why, setWhy] = useState('')
  const set = (change: Partial<PopulationDraft>) => setDraft((was) => ({ ...was, ...change }))

  // What can be read: the tables of the transformations, the references, and the datasets of the data sources.
  const readable = useQuery({ queryKey: transformationKeys.readable, queryFn: getReadable })
  const readables = readable.data === undefined ? undefined : readablesOf(readable.data)
  const chosen = readables?.find((each) => each.key === draft.dataset)
  const reading = { hasDataset: draft.dataset !== '', columns: chosen?.columns ?? [] }

  // The fields it has from its entity, which every population of the entity has. They are
  // defined there, and here only say where this population's dataset holds them.
  const of = layer.entities.find((each) => each.id === draft.comprisedOf)
  const inherited = [
    ...(of?.universalPopulation?.segmentFields ?? []).map((field) => ({
      id: field.id,
      type: 'Segment' as const,
      holds: field.target !== undefined ? `Key of ${labelOf(layer.entities.find((each) => each.id === field.target) ?? { id: field.target })}` : kindWord(field.kind ?? 'text'),
      cannot: null,
    })),
    ...(of?.universalPopulation?.attributeFields ?? []).map((field) => ({
      id: field.id,
      type: 'Attribute' as const,
      holds: kindHeldWord(field.kind, field.forms),
      // A field has one source: one that is worked out by its formula is not read from a dataset too.
      cannot: field.expression !== undefined ? 'Worked out by its formula' : field.forms.length > 0 ? 'A list or a map is not read yet' : null,
    })),
  ]
  const setInherited = (id: string, change: Partial<InheritedColumn>) =>
    setDraft((was) => ({
      ...was,
      inherited: { ...was.inherited, [id]: { ...(was.inherited[id] ?? { column: '', all: '' }), ...change } },
    }))

  // When a dataset is chosen, a column the other dataset has too is kept, and a field without
  // one is given the column named as it is, when there is one.
  const choose = (key: string) => {
    const next = readables?.find((each) => each.key === key)
    const columnFor = (id: string, was: string) =>
      next === undefined ? was : next.columns.some((column) => column.name === was) ? was : likelyColumn(id, next.columns)
    setDraft((was) => ({
      ...was,
      dataset: key,
      segments: was.segments.map((field) => ({ ...field, column: columnFor(field.id.trim(), field.column) })),
      attributes: was.attributes.map((field) => ({ ...field, column: columnFor(field.id.trim(), field.column) })),
      inherited: Object.fromEntries(
        inherited
          .filter((field) => field.cannot === null)
          .map((field) => [
            field.id,
            { all: was.inherited[field.id]?.all ?? '', column: columnFor(field.id, was.inherited[field.id]?.column ?? '') },
          ]),
      ),
    }))
  }

  /** The dataset the form names: the one chosen, or the one the population is read from when that is no longer among what can be read. */
  const named = () => {
    if (draft.dataset === '') return undefined
    if (chosen) return chosen.dataset
    if (mapping && datasetText(mapping.dataset) === draft.dataset) return mapping.dataset
    const [schema, ...name] = draft.dataset.split('.')
    return { schema, name: name.join('.') }
  }

  const save = useMutation({
    mutationFn: () =>
      savePopulation(
        populationOf(draft),
        populationMappingOf(draft, named(), {
          segments: inherited.filter((field) => field.type === 'Segment').map((field) => field.id),
          attributes: inherited.filter((field) => field.type === 'Attribute' && field.cannot === null).map((field) => field.id),
        }),
        why,
      ),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: semanticKeys.layer })
      onSaved(draft.id.trim())
    },
  })

  const entities: Choice[] = layer.entities.map((each) => ({ id: each.id, label: labelOf(each) }))
  // A population is made of the things of an entity, so there the entity goes by what they are called together.
  const made: Choice[] = layer.entities.map((each) => ({ id: each.id, label: allLabelOf(each) }))

  const submit = (event: FormEvent) => {
    event.preventDefault()
    save.mutate()
  }

  return (
    <Dialog title={population ? `Change population ${population.id}` : 'New population'} onClose={onClose} wide>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <div className="field-row even">
            <div className="field">
              <label htmlFor={`${formId}-id`}>ID</label>
              <input
                id={`${formId}-id`}
                type="text"
                className="mono"
                value={draft.id}
                disabled={population !== undefined}
                autoFocus={population === undefined}
                autoComplete="off"
                spellCheck={false}
                aria-describedby={`${formId}-id-hint`}
                onChange={(event) => set({ id: event.target.value })}
              />
            </div>
            <div className="field">
              <label htmlFor={`${formId}-name`}>
                <span>Name</span>
                <span className="field-kind">Optional</span>
              </label>
              <input
                id={`${formId}-name`}
                type="text"
                value={draft.name}
                maxLength={200}
                autoComplete="off"
                onChange={(event) => set({ name: event.target.value })}
              />
            </div>
          </div>
          <p className="field-hint after-row" id={`${formId}-id-hint`}>
            {population
              ? 'The ID is what everything else names the population by, so it stays.'
              : 'Lower-case letters, digits, underscores, and hyphens, such as open-sales-orders. No entity has the same ID, and it cannot be changed later.'}
          </p>

          <div className="field">
            <label htmlFor={`${formId}-description`}>
              <span>Description</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-description`}
              rows={2}
              maxLength={2000}
              placeholder="Which ones these are, and what the population is for."
              value={draft.description}
              onChange={(event) => set({ description: event.target.value })}
            />
          </div>

          <div className="field">
            <label htmlFor={`${formId}-entity`}>Comprised of</label>
            <select id={`${formId}-entity`} value={draft.comprisedOf} onChange={(event) => set({ comprisedOf: event.target.value })}>
              <option value="">Choose an entity…</option>
              {made.map((each) => (
                <option key={each.id} value={each.id}>
                  {each.label}
                </option>
              ))}
            </select>
            <p className="field-hint">The entity whose things the members are. Formulas name its fields.</p>
          </div>

          <div className="field">
            <label htmlFor={`${formId}-condition`}>
              <span>Condition</span>
              <span className="field-kind">Optional</span>
            </label>
            <input
              id={`${formId}-condition`}
              type="text"
              className="mono"
              placeholder='equals(status, "open")'
              value={draft.condition}
              autoComplete="off"
              spellCheck={false}
              aria-describedby={`${formId}-condition-hint`}
              onChange={(event) => set({ condition: event.target.value })}
            />
            <p className="field-hint" id={`${formId}-condition-hint`}>
              Which of the entity&apos;s things are members. Left empty, every one is.
            </p>
          </div>

          <FormulaHelp />

          <DatasetField
            readables={readables}
            error={readable.error}
            onRetry={() => void readable.refetch()}
            value={draft.dataset}
            none="No dataset yet"
            hint="A table or view that holds what is said of the members already worked out: one row for all of them, and one for each combination of segment values it answers for. A row is looked up, and nothing is added up. A population can be defined without one."
            onChoose={choose}
          />

          <SegmentDrafts drafts={draft.segments} onChange={(segments) => set({ segments })} entities={entities} reading={reading} />
          <AttributeDrafts drafts={draft.attributes} onChange={(attributes) => set({ attributes })} of="population" reading={reading} />
          <RelationDrafts drafts={draft.relations} onChange={(relations) => set({ relations })} of="population" entities={entities} />

          {inherited.length > 0 && (
            <MappingTable
              legend={`Fields from ${of ? allLabelOf(of) : draft.comprisedOf}`}
              hint="What every population of the entity has. They are defined with the entity, and here only say where this population's dataset holds them."
              headings={[
                { text: 'Type', className: 'for-kind' },
                { text: 'Holds', className: 'for-kind' },
                { text: 'Column', className: 'for-column' },
                { text: 'All members marked by', className: 'for-target' },
              ]}
            >
              {inherited.map((field) => (
                <tr key={field.id}>
                  <td className="mono">{field.id}</td>
                  <td>{field.type}</td>
                  <td>{field.holds}</td>
                  <td>
                    {field.cannot === null ? (
                      <ColumnChoice
                        label={`Column of inherited ${field.type.toLowerCase()} ${field.id}`}
                        columns={reading.columns}
                        value={draft.inherited[field.id]?.column ?? ''}
                        none={reading.hasDataset ? 'Not read' : 'No dataset'}
                        disabled={!reading.hasDataset}
                        onChoose={(column) => setInherited(field.id, { column })}
                      />
                    ) : (
                      <span className="muted">{field.cannot}</span>
                    )}
                  </td>
                  <td>
                    {field.type === 'Segment' && (
                      <input
                        type="text"
                        aria-label={`What marks all members in inherited segment ${field.id}`}
                        placeholder="An empty column"
                        value={draft.inherited[field.id]?.all ?? ''}
                        disabled={(draft.inherited[field.id]?.column ?? '') === ''}
                        autoComplete="off"
                        spellCheck={false}
                        onChange={(event) => setInherited(field.id, { all: event.target.value })}
                      />
                    )}
                  </td>
                </tr>
              ))}
            </MappingTable>
          )}

          <div className="field comment-field">
            <label htmlFor={`${formId}-why`}>
              <span>Why</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-why`}
              rows={2}
              maxLength={2000}
              placeholder={`Why the population is ${population ? 'changed' : 'defined'}. It is kept in its history.`}
              value={why}
              onChange={(event) => setWhy(event.target.value)}
            />
          </div>

          {save.isError && <ErrorNote error={save.error} />}
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={save.isPending}>
            {save.isPending ? 'Saving…' : population ? 'Save changes' : 'Define population'}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
