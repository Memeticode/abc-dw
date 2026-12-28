import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { allLabelOf, labelOf, saveEntity, semanticKeys, type Entity, type SemanticLayer } from '../../api/semantic'
import { getReadable, transformationKeys } from '../../api/transformations'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { draftOfEntity, entityMappingOf, entityOf, type EntityDraft } from './drafts'
import { AttributeDrafts, PopulationFieldDrafts, RelationDrafts, type Choice } from './FieldDrafts'
import { FormulaHelp } from './FormulaHelp'
import { datasetText, likelyColumn, readablesOf } from './mapping'
import { DatasetField } from './MappingFields'

/**
 * The form that defines an entity: a new one, or the one given, whose ID then stays. It asks
 * what one of its things is called and what all of them are called together, and holds what
 * the entity is and where it is read from as one: the dataset that holds one row for each, and
 * beside each field the column it is read from. An entity can be defined with no dataset, and
 * be given one later. The two are saved as one change. Whether
 * what was filled in holds together is for the server to say, in its own words, and the form
 * stays open with them until it does.
 */
export function EntityDialog({
  layer,
  entity,
  onClose,
  onSaved,
}: {
  layer: SemanticLayer
  /** The entity to change. Left out, a new one is defined. */
  entity?: Entity
  onClose: () => void
  /** Called with the ID of the entity once it has been saved. */
  onSaved: (id: string) => void
}) {
  const formId = useId()
  const queryClient = useQueryClient()
  const mapping = entity && layer.entityMappings.find((each) => each.entity === entity.id)
  const [draft, setDraft] = useState<EntityDraft>(() => draftOfEntity(entity, mapping))
  const [why, setWhy] = useState('')
  const set = (change: Partial<EntityDraft>) => setDraft((was) => ({ ...was, ...change }))

  // What can be read: the tables of the transformations, the references, and the datasets of the data sources.
  const readable = useQuery({ queryKey: transformationKeys.readable, queryFn: getReadable })
  const readables = readable.data === undefined ? undefined : readablesOf(readable.data)
  const chosen = readables?.find((each) => each.key === draft.dataset)
  const reading = { hasDataset: draft.dataset !== '', columns: chosen?.columns ?? [] }

  // When a dataset is chosen, a column the other dataset has too is kept, and a field without
  // one is given the column named as it is, when there is one.
  const choose = (key: string) => {
    const next = readables?.find((each) => each.key === key)
    const columnIn = <T extends { id: string; column: string }>(field: T): T =>
      next === undefined
        ? field
        : {
            ...field,
            column: next.columns.some((column) => column.name === field.column) ? field.column : likelyColumn(field.id.trim(), next.columns),
          }
    setDraft((was) => ({
      ...was,
      dataset: key,
      attributes: was.attributes.map(columnIn),
      relations: was.relations.map(columnIn),
    }))
  }

  /** The dataset the form names: the one chosen, or the one the entity is read from when that is no longer among what can be read. */
  const named = () => {
    if (draft.dataset === '') return undefined
    if (chosen) return chosen.dataset
    if (mapping && datasetText(mapping.core.dataset) === draft.dataset) return mapping.core.dataset
    const [schema, ...name] = draft.dataset.split('.')
    return { schema, name: name.join('.') }
  }

  const save = useMutation({
    mutationFn: () => saveEntity(entityOf(draft), entityMappingOf(draft, named()), why),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: semanticKeys.layer })
      onSaved(draft.id.trim())
    },
  })

  // An entity can lead to itself, as an employee does to a manager, also while it is being defined.
  const ownId = draft.id.trim()
  const own: Choice = { id: ownId, label: draft.name.trim() === '' ? ownId : draft.name.trim() }
  const entities: Choice[] = [
    ...layer.entities.filter((each) => each.id !== ownId).map((each) => ({ id: each.id, label: labelOf(each) })),
    ...(ownId === '' ? [] : [own]),
  ]

  // The relation fields that lead back to this entity from the members of a population.
  const relationsOf = (populationId: string): Choice[] => {
    const population = layer.populations.find((each) => each.id === populationId)
    if (population === undefined) return []
    const fields =
      population.comprisedOf === ownId
        ? draft.relations.map((field) => ({ id: field.id.trim(), target: field.target }))
        : (layer.entities.find((each) => each.id === population.comprisedOf)?.relationFields ?? [])
    return fields.filter((field) => field.target === ownId && field.id !== '').map((field) => ({ id: field.id, label: field.id }))
  }

  // The fields that can stand for one of them: those that hold one plain value.
  const representable = draft.attributes
    .filter((field) => field.id.trim() !== '' && field.forms === '' && field.kind !== 'json')
    .map((field) => field.id.trim())

  // Where a relation or a population field is linked to: the dataset of the entity at its other end.
  const datasetOf = (entityId: string) => {
    if (entityId === ownId) return draft.dataset === '' ? null : draft.dataset
    const other = layer.entityMappings.find((each) => each.entity === entityId)
    return other ? datasetText(other.core.dataset) : null
  }
  const calledOf = (entityId: string) => {
    if (entityId === ownId) return own.label
    const other = layer.entities.find((each) => each.id === entityId)
    return other ? allLabelOf(other) : entityId
  }
  const linkedTo = (entityId: string) => {
    const dataset = datasetOf(entityId)
    return dataset === null ? (
      <span className="muted">the dataset of {calledOf(entityId)}, which is not named yet</span>
    ) : (
      <>
        <span className="mono">{dataset}</span>
        <span className="muted">, the dataset of {calledOf(entityId)}</span>
      </>
    )
  }
  const linkedBack = (populationId: string, relation: string) => {
    const population = layer.populations.find((each) => each.id === populationId)
    if (population === undefined) return null
    const dataset = datasetOf(population.comprisedOf)
    const back = relation === '' ? '' : `, each led back by its ${relation}`
    return dataset === null ? (
      <span className="muted">
        the dataset of {calledOf(population.comprisedOf)}, which is not named yet{back}
      </span>
    ) : (
      <>
        <span className="mono">{dataset}</span>
        <span className="muted">
          , the dataset of {calledOf(population.comprisedOf)}
          {back}
        </span>
      </>
    )
  }

  const submit = (event: FormEvent) => {
    event.preventDefault()
    save.mutate()
  }

  return (
    <Dialog title={entity ? `Change entity ${entity.id}` : 'New entity'} onClose={onClose} wide>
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
                disabled={entity !== undefined}
                autoFocus={entity === undefined}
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
            {entity
              ? 'The ID is what everything else names the entity by, so it stays.'
              : 'Lower-case letters, digits, underscores, and hyphens, such as sales-order. Everything else names the entity by its ID, so it cannot be changed later.'}
          </p>

          <div className="field">
            <label htmlFor={`${formId}-all-name`}>
              <span>Name of all of them</span>
              <span className="field-kind">Optional</span>
            </label>
            <input
              id={`${formId}-all-name`}
              type="text"
              value={draft.allName}
              maxLength={200}
              autoComplete="off"
              aria-describedby={`${formId}-all-name-hint`}
              onChange={(event) => set({ allName: event.target.value })}
            />
            <p className="field-hint" id={`${formId}-all-name-hint`}>
              What they are called together, such as Sales Orders, where the name above is what one of them is called,
              such as Sales Order. It heads the entity on its page, in the list, and in the graph. Left empty, the name
              of one stands there.
            </p>
          </div>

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
            hint="The table or view that holds one row for each of them. One that holds it on many rows is no dataset for it: a transformation makes one first. An entity can be defined without one and be given it later."
            onChoose={choose}
          />

          <FormulaHelp />

          <AttributeDrafts drafts={draft.attributes} onChange={(attributes) => set({ attributes })} of="entity" reading={reading} />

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

          <RelationDrafts
            drafts={draft.relations}
            onChange={(relations) => set({ relations })}
            of="entity"
            entities={entities}
            reading={reading}
            linkedTo={linkedTo}
          />
          <PopulationFieldDrafts
            drafts={draft.populations}
            onChange={(populations) => set({ populations })}
            populations={layer.populations.map((each) => ({ id: each.id, label: labelOf(each) }))}
            relationsOf={relationsOf}
            linkedTo={linkedBack}
          />

          <div className="field comment-field">
            <label htmlFor={`${formId}-why`}>
              <span>Why</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-why`}
              rows={2}
              maxLength={2000}
              placeholder={`Why the entity is ${entity ? 'changed' : 'defined'}. It is kept in its history.`}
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
            {save.isPending ? 'Saving…' : entity ? 'Save changes' : 'Define entity'}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
