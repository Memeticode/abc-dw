import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import {
  allLabelOf,
  labelOf,
  listExpressionFunctions,
  savePopulation,
  semanticKeys,
  type Population,
  type SemanticLayer,
} from '../../api/semantic'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { draftOfPopulation, populationOf, type PopulationDraft } from './drafts'
import { AttributeDrafts, RelationDrafts, SegmentDrafts, type Choice } from './FieldDrafts'

/** How an expression is written, with the functions there are, folded away until it is asked for. */
function ExpressionHelp() {
  const functions = useQuery({ queryKey: semanticKeys.functions, queryFn: listExpressionFunctions, staleTime: Infinity })
  return (
    <details className="expression-help">
      <summary>How an expression is written</summary>
      <p>
        A field is written as its ID, and the way to a field of something it leads to with dots:{' '}
        <code>status</code>, <code>customer.country</code>. A text stands between double quotes, and other values as
        they are: <code>&quot;open&quot;</code>, <code>42</code>, <code>1234.5</code>, <code>true</code>,{' '}
        <code>2026-03-01</code>. A function is written with what it is applied to in brackets:{' '}
        <code>equals(status, &quot;open&quot;)</code>, <code>sum(amount)</code>, <code>count()</code>. There are no
        signs between values: an ID may hold a hyphen, so everything is said by a function.
      </p>
      {functions.isError && <ErrorNote error={functions.error} onRetry={() => functions.refetch()} />}
      {functions.data && (
        <dl className="values">
          {functions.data.map((each) => (
            <div key={each.id}>
              <dt className="mono">{each.id}</dt>
              <dd>{each.does}</dd>
            </div>
          ))}
        </dl>
      )}
    </details>
  )
}

/**
 * The form that defines a population: a new one, or the one given, whose ID then stays. Its
 * expressions are typed as lines of text. Whether what was filled in holds together is for
 * the server to say, in its own words, and the form stays open with them until it does.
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
  const [draft, setDraft] = useState<PopulationDraft>(() => draftOfPopulation(population, comprisedOf))
  const [why, setWhy] = useState('')
  const set = (change: Partial<PopulationDraft>) => setDraft((was) => ({ ...was, ...change }))

  const save = useMutation({
    mutationFn: () => savePopulation(populationOf(draft), why),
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
            <p className="field-hint">The entity whose things the members are. Expressions name its fields.</p>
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

          <ExpressionHelp />

          <SegmentDrafts drafts={draft.segments} onChange={(segments) => set({ segments })} entities={entities} />
          <AttributeDrafts drafts={draft.attributes} onChange={(attributes) => set({ attributes })} of="population" />
          <RelationDrafts drafts={draft.relations} onChange={(relations) => set({ relations })} of="population" entities={entities} />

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
