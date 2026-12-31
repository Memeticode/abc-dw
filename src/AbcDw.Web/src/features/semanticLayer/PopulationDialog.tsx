import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { pluralLabelOf, savePopulation, semanticKeys, singularLabelOf, type Population, type SemanticLayer } from '../../api/semantic'
import { getReadable, transformationKeys } from '../../api/transformations'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { draftOfPopulation, populationMappingOf, populationOf, type PopulationDraft } from './drafts'
import { EntityFieldDrafts, SaidDrafts, type Choice, type PopulationChoice } from './FieldDrafts'
import { FormulaHelp } from './FormulaHelp'
import { datasetText, likelyColumn, readablesOf } from './mapping'
import { DatasetField } from './MappingFields'
import { idFrom } from './words'

/** A population at the other end of a field, as the form says it: what all of its entities are called, and the dataset they are read from. */
interface End {
  called: string
  dataset: string | null
}

/**
 * The form that defines a population: a new one, or the one given, whose two IDs then stay.
 * It asks what one of its entities is called and what all of them are called together, and
 * the ID of each: the singular one, which a field that leads to one of them names, and the
 * plural one, which the population is addressed by. For a new population each ID is suggested
 * from its name until it is typed. The form holds what the population is and where it is read
 * from as one: the dataset that holds one row for each entity, and beside each field the
 * column it is read from. The fields of each entity are one list, in the order they are shown
 * in, and what is said of all of them together, its segments, subsets, and attributes, is
 * another. A population can be defined with
 * no dataset, and be given one later. The two are saved as one change. Whether what was
 * filled in holds together is for the server to say, in its own words, and the form stays
 * open with them until it does.
 */
export function PopulationDialog({
  layer,
  population,
  onClose,
  onSaved,
}: {
  layer: SemanticLayer
  /** The population to change. Left out, a new one is defined. */
  population?: Population
  onClose: () => void
  /** Called with the plural ID of the population once it has been saved. */
  onSaved: (pluralId: string) => void
}) {
  const formId = useId()
  const queryClient = useQueryClient()
  const mapping = population && layer.populationMappings.find((each) => each.population === population.pluralId)
  const [draft, setDraft] = useState<PopulationDraft>(() => draftOfPopulation(population, mapping))
  const [why, setWhy] = useState('')
  const set = (change: Partial<PopulationDraft>) => setDraft((was) => ({ ...was, ...change }))

  // The IDs of a new population follow its names until an ID is typed. One that is emptied follows its name again.
  const isNew = population === undefined
  const [typed, setTyped] = useState({ singularId: false, pluralId: false })

  // What can be read: the tables of the transformations, the references, and the datasets of the data sources.
  const readable = useQuery({ queryKey: transformationKeys.readable, queryFn: getReadable })
  const readables = readable.data === undefined ? undefined : readablesOf(readable.data)
  const chosen = readables?.find((each) => each.key === draft.dataset)
  const reading = { hasDataset: draft.dataset !== '', columns: chosen?.columns ?? [] }

  // When a dataset is chosen, a column the other dataset has too is kept, and a field without
  // one is given the column named as it is, when there is one.
  const choose = (key: string) => {
    const next = readables?.find((each) => each.key === key)
    const columnIn = <T extends { id: string; column: string; type: string }>(field: T): T =>
      next === undefined || field.type === 'population'
        ? field
        : {
            ...field,
            column: next.columns.some((column) => column.name === field.column) ? field.column : likelyColumn(field.id.trim(), next.columns),
          }
    setDraft((was) => ({
      ...was,
      dataset: key,
      fields: was.fields.map(columnIn),
    }))
  }

  /** The dataset the form names: the one chosen, or the one the population is read from when that is no longer among what can be read. */
  const named = () => {
    if (draft.dataset === '') return undefined
    if (chosen) return chosen.dataset
    if (mapping && datasetText(mapping.core.dataset) === draft.dataset) return mapping.core.dataset
    const [schema, ...name] = draft.dataset.split('.')
    return { schema, name: name.join('.') }
  }

  const save = useMutation({
    mutationFn: () => savePopulation(populationOf(draft), populationMappingOf(draft, named()), why),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: semanticKeys.layer })
      onSaved(draft.pluralId.trim())
    },
  })

  // A population can lead to itself, as employees do to a manager, also while it is being defined. It is then named by
  // the IDs the form has: by the singular one where a field leads to one of its entities, and by the plural one where
  // a field leads to many.
  const ownSingular = draft.singularId.trim()
  const ownPlural = draft.pluralId.trim()
  const ownOne = draft.singularName.trim() === '' ? ownSingular : draft.singularName.trim()
  const ownAll = draft.pluralName.trim() === '' ? (ownPlural === '' ? ownOne : ownPlural) : draft.pluralName.trim()
  // The others are those that go by neither ID of the form: one that does is this population, as the form has it.
  const others = layer.populations.filter((each) => each.pluralId !== ownPlural && each.singularId !== ownSingular)
  const populations: PopulationChoice[] = [
    ...others.map((each) => ({ singularId: each.singularId, pluralId: each.pluralId, one: singularLabelOf(each), all: pluralLabelOf(each) })),
    ...(ownSingular === '' && ownPlural === '' ? [] : [{ singularId: ownSingular, pluralId: ownPlural, one: ownOne, all: ownAll }]),
  ]

  // The relation fields of a population that lead back to this one: its own as the form has them, for one that leads
  // to its own entities. A relation field names what it leads to by the singular ID.
  const relationsOf = (pluralId: string): Choice[] => {
    const fields =
      pluralId === ownPlural
        ? draft.fields.filter((field) => field.type === 'relation').map((field) => ({ id: field.id.trim(), target: field.target }))
        : (others.find((each) => each.pluralId === pluralId)?.entityRelationFields ?? [])
    return fields.filter((field) => ownSingular !== '' && field.target === ownSingular && field.id !== '').map((field) => ({ id: field.id, label: field.id }))
  }

  // The population as the form says it now, which is what its formulas are written against: a field that was added
  // or given another ID is there to name before it is saved.
  const asTheFormHasIt = populationOf(draft)

  // The fields that can stand for one of them: those that hold one plain value.
  const representable = draft.fields
    .filter((field) => field.type === 'attribute' && field.id.trim() !== '' && field.forms === '' && field.kind !== 'json')
    .map((field) => field.id.trim())

  // Where a relation or a population field is linked to: the dataset of the population at its other end.
  const ownEnd: End = { called: ownAll, dataset: draft.dataset === '' ? null : draft.dataset }
  const endOf = (other: Population | undefined, id: string): End => {
    if (other === undefined) return { called: id, dataset: null }
    const read = layer.populationMappings.find((each) => each.population === other.pluralId)
    return { called: pluralLabelOf(other), dataset: read ? datasetText(read.core.dataset) : null }
  }
  // A relation field names the population it leads to by its singular ID, and a population field by its plural ID.
  const ledToOne = (singularId: string) =>
    singularId === ownSingular ? ownEnd : endOf(others.find((each) => each.singularId === singularId), singularId)
  const ledToMany = (pluralId: string) => (pluralId === ownPlural ? ownEnd : endOf(others.find((each) => each.pluralId === pluralId), pluralId))
  const linked = (end: End, back = '') =>
    end.dataset === null ? (
      <span className="muted">
        the dataset of {end.called}, which is not named yet{back}
      </span>
    ) : (
      <>
        <span className="mono">{end.dataset}</span>
        <span className="muted">
          , the dataset of {end.called}
          {back}
        </span>
      </>
    )
  const linkedTo = (singularId: string) => linked(ledToOne(singularId))
  const linkedBack = (pluralId: string, relation: string) => linked(ledToMany(pluralId), relation === '' ? '' : `, each led back by its ${relation}`)

  const submit = (event: FormEvent) => {
    event.preventDefault()
    save.mutate()
  }

  return (
    <Dialog title={population ? `Change population ${population.pluralId}` : 'New population'} onClose={onClose} wide wider>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <div className="field-row even">
            <div className="field">
              <label htmlFor={`${formId}-singular-name`}>
                <span>Singular name</span>
                <span className="field-kind">Optional</span>
              </label>
              <input
                id={`${formId}-singular-name`}
                type="text"
                value={draft.singularName}
                maxLength={200}
                autoFocus={isNew}
                autoComplete="off"
                placeholder="Sales Order"
                aria-describedby={`${formId}-names-hint`}
                onChange={(event) =>
                  set({
                    singularName: event.target.value,
                    ...(isNew && !typed.singularId ? { singularId: idFrom(event.target.value) } : {}),
                  })
                }
              />
            </div>
            <div className="field">
              <label htmlFor={`${formId}-plural-name`}>
                <span>Plural name</span>
                <span className="field-kind">Optional</span>
              </label>
              <input
                id={`${formId}-plural-name`}
                type="text"
                value={draft.pluralName}
                maxLength={200}
                autoComplete="off"
                placeholder="Sales Orders"
                aria-describedby={`${formId}-names-hint`}
                onChange={(event) =>
                  set({
                    pluralName: event.target.value,
                    ...(isNew && !typed.pluralId ? { pluralId: idFrom(event.target.value) } : {}),
                  })
                }
              />
            </div>
          </div>
          <p className="field-hint after-row" id={`${formId}-names-hint`}>
            What one of them is called, and what all of them are called together. The plural name heads the population
            on its page, in the list, and in the graph. Left empty, the IDs stand there.
          </p>

          <div className="field-row even">
            <div className="field">
              <label htmlFor={`${formId}-singular-id`}>Singular ID</label>
              <input
                id={`${formId}-singular-id`}
                type="text"
                className="mono"
                value={draft.singularId}
                disabled={!isNew}
                autoComplete="off"
                spellCheck={false}
                placeholder="sales_order"
                aria-describedby={`${formId}-ids-hint`}
                onChange={(event) => {
                  setTyped((was) => ({ ...was, singularId: event.target.value !== '' }))
                  set({ singularId: event.target.value })
                }}
              />
            </div>
            <div className="field">
              <label htmlFor={`${formId}-plural-id`}>Plural ID</label>
              <input
                id={`${formId}-plural-id`}
                type="text"
                className="mono"
                value={draft.pluralId}
                disabled={!isNew}
                autoComplete="off"
                spellCheck={false}
                placeholder="sales_orders"
                aria-describedby={`${formId}-ids-hint`}
                onChange={(event) => {
                  setTyped((was) => ({ ...was, pluralId: event.target.value !== '' }))
                  set({ pluralId: event.target.value })
                }}
              />
            </div>
          </div>
          <p className="field-hint after-row" id={`${formId}-ids-hint`}>
            {isNew
              ? 'Lower-case letters, digits, underscores, and hyphens. Each is suggested from its name until it is typed. The population is addressed by its plural ID, and a field that leads to one of them names the singular ID, so neither can be changed later.'
              : 'The IDs are what everything else names the population by, so they stay.'}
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
              placeholder="What one of these is, and what tells it from the next."
              value={draft.description}
              onChange={(event) => set({ description: event.target.value })}
            />
          </div>

          <DatasetField
            readables={readables}
            error={readable.error}
            onRetry={() => void readable.refetch()}
            value={draft.dataset}
            none="No dataset yet"
            hint="The table or view that holds one row for each of them. One that holds it on many rows is no dataset for it: a transformation makes one first. A population can be defined without one and be given it later."
            onChoose={choose}
          />

          <FormulaHelp of={asTheFormHasIt} populations={[...others, asTheFormHasIt]} />

          <EntityFieldDrafts
            drafts={draft.fields}
            onChange={(fields) => set({ fields })}
            populations={populations}
            relationsOf={relationsOf}
            reading={reading}
            linkedTo={linkedTo}
            linkedBack={linkedBack}
          />

          <div className="field after-drafts">
            <label htmlFor={`${formId}-representation`}>
              <span>Representation field</span>
              <span className="field-kind">Optional</span>
            </label>
            <select
              id={`${formId}-representation`}
              value={draft.representation}
              aria-describedby={`${formId}-representation-hint`}
              onChange={(event) => set({ representation: event.target.value })}
            >
              <option value="">None: its key stands for it</option>
              {/* One that is named and is no longer a field that can stand for it is still shown, so that what is saved is what is seen. */}
              {draft.representation !== '' && !representable.includes(draft.representation) && (
                <option value={draft.representation}>{draft.representation}</option>
              )}
              {representable.map((id) => (
                <option key={id} value={id}>
                  {id}
                </option>
              ))}
            </select>
            <p className="field-hint" id={`${formId}-representation-hint`}>
              The attribute field that stands for one of them where it is shown, such as the name of a customer in place
              of its ID. One plain value.
            </p>
          </div>

          <SaidDrafts drafts={draft.said} onChange={(said) => set({ said })} populations={populations} />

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
