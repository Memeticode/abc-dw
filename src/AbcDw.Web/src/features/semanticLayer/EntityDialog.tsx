import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { labelOf, saveEntity, semanticKeys, type Entity, type SemanticLayer } from '../../api/semantic'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { draftOfEntity, entityOf, type EntityDraft } from './drafts'
import { AttributeDrafts, PopulationFieldDrafts, RelationDrafts, type Choice } from './FieldDrafts'

/**
 * The form that defines an entity: a new one, or the one given, whose ID then stays. It asks
 * what one of its things is called and what all of them are called together. Whether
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
  const [draft, setDraft] = useState<EntityDraft>(() => draftOfEntity(entity))
  const [why, setWhy] = useState('')
  const set = (change: Partial<EntityDraft>) => setDraft((was) => ({ ...was, ...change }))

  const save = useMutation({
    mutationFn: () => saveEntity(entityOf(draft), why),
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

          <AttributeDrafts drafts={draft.attributes} onChange={(attributes) => set({ attributes })} of="entity" />
          <RelationDrafts drafts={draft.relations} onChange={(relations) => set({ relations })} of="entity" entities={entities} />
          <PopulationFieldDrafts
            drafts={draft.populations}
            onChange={(populations) => set({ populations })}
            populations={layer.populations.map((each) => ({ id: each.id, label: labelOf(each) }))}
            relationsOf={relationsOf}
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
