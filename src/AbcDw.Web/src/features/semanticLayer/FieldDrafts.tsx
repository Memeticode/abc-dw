import type { ReactNode } from 'react'
import type { ValueKind } from '../../api/semantic'
import { PlusIcon, TrashIcon } from '../../components/icons'
import {
  anEntity,
  blankAttribute,
  blankPopulationField,
  blankRelation,
  blankSegment,
  type AttributeDraft,
  type PopulationFieldDraft,
  type RelationDraft,
  type SegmentDraft,
} from './drafts'
import { formsOf, formsWord, kindWord, offeredForms, valueKinds } from './words'

// The fields of a definition as a form holds them: a table for each kind of field, with a row
// to fill in for each field, what does not fit a cell on lines of their own under it, and a
// button that adds a field.

/** Something to choose in a list: an entity, a population, or a field. */
export interface Choice {
  id: string
  label: string
}

interface Draft {
  draftId: number
  id: string
  name: string
  description: string
}

/** A table of fields under its heading, with the button that adds one. */
function Drafts({
  legend,
  hint,
  none,
  addLabel,
  onAdd,
  head,
  children,
}: {
  legend: string
  hint?: string
  none: string
  addLabel: string
  onAdd: () => void
  /** The headings after ID and Name, and before the one over what removes a field. */
  head: ReactNode
  /** The rows, or nothing when there is no field. */
  children: ReactNode[]
}) {
  return (
    <fieldset className="field-drafts">
      <legend>{legend}</legend>
      {hint && <p className="field-hint">{hint}</p>}
      {children.length === 0 ? (
        <p className="muted">{none}</p>
      ) : (
        <table>
          <thead>
            <tr>
              <th scope="col">ID</th>
              <th scope="col">Name</th>
              {head}
              <th scope="col" className="for-remove">
                <span className="visually-hidden">Remove</span>
              </th>
            </tr>
          </thead>
          {children}
        </table>
      )}
      <button type="button" className="button small" onClick={onAdd}>
        <PlusIcon />
        {addLabel}
      </button>
    </fieldset>
  )
}

/** The cells every field starts with: its ID and what it is called. */
function Naming<T extends Draft>({ draft, what, update }: { draft: T; what: string; update: (change: Partial<Draft>) => void }) {
  return (
    <>
      <td>
        <input
          type="text"
          className="mono"
          aria-label={`ID of ${what}`}
          value={draft.id}
          autoComplete="off"
          spellCheck={false}
          onChange={(event) => update({ id: event.target.value })}
        />
      </td>
      <td>
        <input
          type="text"
          aria-label={`Name of ${what}`}
          placeholder="Optional"
          value={draft.name}
          autoComplete="off"
          onChange={(event) => update({ name: event.target.value })}
        />
      </td>
    </>
  )
}

function Remove({ what, onRemove }: { what: string; onRemove: () => void }) {
  return (
    <td>
      <button type="button" className="icon-button" aria-label={`Remove ${what}`} onClick={onRemove}>
        <TrashIcon />
      </button>
    </td>
  )
}

/** A line under a field, as wide as the table, for what does not fit a cell, with what it is before it. */
function Line({ label, span, children }: { label: string; span: number; children: ReactNode }) {
  return (
    <tr className="under">
      <td colSpan={span}>
        <label>
          <span>{label}</span>
          {children}
        </label>
      </td>
    </tr>
  )
}

function Description({ draft, what, span, update }: { draft: Draft; what: string; span: number; update: (change: Partial<Draft>) => void }) {
  return (
    <Line label="Description" span={span}>
      <input
        type="text"
        aria-label={`Description of ${what}`}
        placeholder="What it stands for. Optional."
        value={draft.description}
        maxLength={2000}
        onChange={(event) => update({ description: event.target.value })}
      />
    </Line>
  )
}

function Expression({ value, what, placeholder, span, onChange }: { value: string; what: string; placeholder: string; span: number; onChange: (value: string) => void }) {
  return (
    <Line label="Expression" span={span}>
      <input
        type="text"
        className="mono"
        aria-label={`Expression of ${what}`}
        placeholder={placeholder}
        value={value}
        autoComplete="off"
        spellCheck={false}
        onChange={(event) => onChange(event.target.value)}
      />
    </Line>
  )
}

function KindChoice({ kind, kinds, what, onChoose }: { kind: ValueKind; kinds: ValueKind[]; what: string; onChoose: (kind: ValueKind) => void }) {
  return (
    <select aria-label={`Kind of ${what}`} value={kind} onChange={(event) => onChoose(event.target.value as ValueKind)}>
      {kinds.map((each) => (
        <option key={each} value={each}>
          {kindWord(each)}
        </option>
      ))}
    </select>
  )
}

function FormsChoice({ forms, what, onChoose }: { forms: string; what: string; onChoose: (forms: string) => void }) {
  // Forms a definition has that are not among those offered, such as a list of lists of lists, stay as they are.
  const choices = offeredForms.includes(forms) ? offeredForms : [...offeredForms, forms]
  return (
    <select aria-label={`Form of ${what}`} value={forms} onChange={(event) => onChoose(event.target.value)}>
      {choices.map((each) => (
        <option key={each} value={each}>
          {formsWord(formsOf(each))}
        </option>
      ))}
    </select>
  )
}

function Chooser({ label, value, choices, onChoose }: { label: string; value: string; choices: Choice[]; onChoose: (id: string) => void }) {
  // What is named and is not there to choose, such as something that was removed since, is still shown.
  const shown = value === '' || choices.some((choice) => choice.id === value) ? choices : [...choices, { id: value, label: value }]
  return (
    <select aria-label={label} value={value} onChange={(event) => onChoose(event.target.value)}>
      <option value="">Choose…</option>
      {shown.map((choice) => (
        <option key={choice.id} value={choice.id}>
          {choice.label}
        </option>
      ))}
    </select>
  )
}

/** The way to change one of the drafts of a list, and to take one out. */
function changing<T extends Draft>(drafts: T[], onChange: (drafts: T[]) => void) {
  return {
    update: (draftId: number) => (change: Partial<T>) =>
      onChange(drafts.map((draft) => (draft.draftId === draftId ? { ...draft, ...change } : draft))),
    remove: (draftId: number) => () => onChange(drafts.filter((draft) => draft.draftId !== draftId)),
  }
}

/**
 * The fields that hold values. Those of an entity say whether they are part of its key, and
 * those of a population how they are worked out.
 */
export function AttributeDrafts({
  drafts,
  onChange,
  of,
}: {
  drafts: AttributeDraft[]
  onChange: (drafts: AttributeDraft[]) => void
  of: 'entity' | 'population'
}) {
  const { update, remove } = changing(drafts, onChange)
  const span = of === 'entity' ? 5 : 4
  return (
    <Drafts
      legend="Attribute fields"
      hint={
        of === 'entity'
          ? 'What is known of each one: a value, or values in a list or a map. Tick Key for what tells one from another.'
          : 'What is said of all the members together, such as how many there are. An expression says how it is worked out, and one without is read from a mapping.'
      }
      none={of === 'entity' ? 'No field holds a value yet.' : 'Nothing is said of all the members yet.'}
      addLabel="Add attribute field"
      onAdd={() => onChange([...drafts, blankAttribute()])}
      head={
        <>
          <th scope="col" className="for-kind">
            Kind
          </th>
          <th scope="col" className="for-kind">
            Form
          </th>
          {of === 'entity' && (
            <th scope="col" className="for-key">
              Key
            </th>
          )}
        </>
      }
    >
      {drafts.map((draft, index) => {
        const what = `attribute field ${index + 1}`
        return (
          <tbody key={draft.draftId}>
            <tr>
              <Naming draft={draft} what={what} update={update(draft.draftId)} />
              <td>
                <KindChoice kind={draft.kind} kinds={valueKinds} what={what} onChoose={(kind) => update(draft.draftId)({ kind })} />
              </td>
              <td>
                <FormsChoice forms={draft.forms} what={what} onChoose={(forms) => update(draft.draftId)({ forms })} />
              </td>
              {of === 'entity' && (
                <td className="check">
                  <input
                    type="checkbox"
                    aria-label={`Attribute field ${index + 1} is part of the key`}
                    checked={draft.isKey}
                    onChange={(event) => update(draft.draftId)({ isKey: event.target.checked })}
                  />
                </td>
              )}
              <Remove what={what} onRemove={remove(draft.draftId)} />
            </tr>
            {of === 'population' && (
              <Expression
                value={draft.expression}
                what={what}
                placeholder="How it is worked out, such as sum(amount). Left empty, it is read from a mapping."
                span={span}
                onChange={(expression) => update(draft.draftId)({ expression })}
              />
            )}
            <Description draft={draft} what={what} span={span} update={update(draft.draftId)} />
          </tbody>
        )
      })}
    </Drafts>
  )
}

/**
 * The fields that lead to an entity. Those of an entity lead to one thing and say whether
 * they are part of its key, and those of a population say in what form the things are held.
 */
export function RelationDrafts({
  drafts,
  onChange,
  of,
  entities,
}: {
  drafts: RelationDraft[]
  onChange: (drafts: RelationDraft[]) => void
  of: 'entity' | 'population'
  /** The entities a field can lead to. */
  entities: Choice[]
}) {
  const { update, remove } = changing(drafts, onChange)
  return (
    <Drafts
      legend="Relation fields"
      hint={
        of === 'entity'
          ? 'What leads from each one to one thing of an entity, such as the customer of an order.'
          : 'Things of an entity that are said of all the members together, such as the top customers.'
      }
      none={of === 'entity' ? 'No field leads to another entity yet.' : 'No things are said of all the members yet.'}
      addLabel="Add relation field"
      onAdd={() => onChange([...drafts, blankRelation()])}
      head={
        <>
          <th scope="col" className="for-target">
            Leads to
          </th>
          {of === 'entity' ? (
            <th scope="col" className="for-key">
              Key
            </th>
          ) : (
            <th scope="col" className="for-kind">
              Form
            </th>
          )}
        </>
      }
    >
      {drafts.map((draft, index) => {
        const what = `relation field ${index + 1}`
        return (
          <tbody key={draft.draftId}>
            <tr>
              <Naming draft={draft} what={what} update={update(draft.draftId)} />
              <td>
                <Chooser
                  label={`Entity that ${what} leads to`}
                  value={draft.target}
                  choices={entities}
                  onChoose={(target) => update(draft.draftId)({ target })}
                />
              </td>
              {of === 'entity' ? (
                <td className="check">
                  <input
                    type="checkbox"
                    aria-label={`Relation field ${index + 1} is part of the key`}
                    checked={draft.isKey}
                    onChange={(event) => update(draft.draftId)({ isKey: event.target.checked })}
                  />
                </td>
              ) : (
                <td>
                  <FormsChoice forms={draft.forms} what={what} onChoose={(forms) => update(draft.draftId)({ forms })} />
                </td>
              )}
              <Remove what={what} onRemove={remove(draft.draftId)} />
            </tr>
            <Description draft={draft} what={what} span={4} update={update(draft.draftId)} />
          </tbody>
        )
      })}
    </Drafts>
  )
}

/** The fields of an entity that lead to many: each the other side of a relation field that leads back. */
export function PopulationFieldDrafts({
  drafts,
  onChange,
  populations,
  relationsOf,
}: {
  drafts: PopulationFieldDraft[]
  onChange: (drafts: PopulationFieldDraft[]) => void
  /** The populations a field can lead to. */
  populations: Choice[]
  /** The relation fields that lead back from the members of a population to the entity. */
  relationsOf: (population: string) => Choice[]
}) {
  const { update, remove } = changing(drafts, onChange)
  return (
    <Drafts
      legend="Population fields"
      hint="What leads from each one to many, such as the orders of a customer: a population whose members each lead back through a relation field of theirs."
      none="No field leads to a population yet."
      addLabel="Add population field"
      onAdd={() => onChange([...drafts, blankPopulationField()])}
      head={
        <>
          <th scope="col" className="for-target">
            Leads to
          </th>
          <th scope="col" className="for-target">
            Led back by
          </th>
        </>
      }
    >
      {drafts.map((draft, index) => {
        const what = `population field ${index + 1}`
        return (
          <tbody key={draft.draftId}>
            <tr>
              <Naming draft={draft} what={what} update={update(draft.draftId)} />
              <td>
                <Chooser
                  label={`Population that ${what} leads to`}
                  value={draft.target}
                  choices={populations}
                  onChoose={(target) => {
                    // When only one relation field leads back, that is the one.
                    const back = relationsOf(target)
                    update(draft.draftId)({ target, relation: back.length === 1 ? back[0].id : '' })
                  }}
                />
              </td>
              <td>
                <Chooser
                  label={`Relation field that leads back to ${what}`}
                  value={draft.relation}
                  choices={relationsOf(draft.target)}
                  onChoose={(relation) => update(draft.draftId)({ relation })}
                />
              </td>
              <Remove what={what} onRemove={remove(draft.draftId)} />
            </tr>
            <Description draft={draft} what={what} span={4} update={update(draft.draftId)} />
          </tbody>
        )
      })}
    </Drafts>
  )
}

/** The fields the members of a population are told apart by. */
export function SegmentDrafts({
  drafts,
  onChange,
  entities,
}: {
  drafts: SegmentDraft[]
  onChange: (drafts: SegmentDraft[]) => void
  /** The entities whose things members can be told apart by. */
  entities: Choice[]
}) {
  const { update, remove } = changing(drafts, onChange)
  // Nothing can be told apart by JSON, which is never looked into.
  const kinds = valueKinds.filter((kind) => kind !== 'json')
  return (
    <Drafts
      legend="Segment fields"
      hint="What the members are told apart by, such as the status of an order or its customer. What is said of all the members can then be asked for one value of it."
      none="The members are not told apart by anything yet."
      addLabel="Add segment field"
      onAdd={() => onChange([...drafts, blankSegment()])}
      head={
        <>
          <th scope="col" className="for-kind">
            Told apart by
          </th>
          <th scope="col" className="for-target">
            Entity
          </th>
        </>
      }
    >
      {drafts.map((draft, index) => {
        const what = `segment field ${index + 1}`
        return (
          <tbody key={draft.draftId}>
            <tr>
              <Naming draft={draft} what={what} update={update(draft.draftId)} />
              <td>
                <select
                  aria-label={`What ${what} tells apart by`}
                  value={draft.holds}
                  onChange={(event) => update(draft.draftId)({ holds: event.target.value as SegmentDraft['holds'] })}
                >
                  {kinds.map((kind) => (
                    <option key={kind} value={kind}>
                      {kindWord(kind)}
                    </option>
                  ))}
                  <option value={anEntity}>An entity</option>
                </select>
              </td>
              <td>
                {draft.holds === anEntity && (
                  <Chooser
                    label={`Entity of ${what}`}
                    value={draft.target}
                    choices={entities}
                    onChoose={(target) => update(draft.draftId)({ target })}
                  />
                )}
              </td>
              <Remove what={what} onRemove={remove(draft.draftId)} />
            </tr>
            <Expression
              value={draft.expression}
              what={what}
              placeholder="What a member has for it, such as status or customer.country. Optional."
              span={4}
              onChange={(expression) => update(draft.draftId)({ expression })}
            />
            {draft.holds !== anEntity && (
              <Line label="Values" span={4}>
                <textarea
                  rows={2}
                  aria-label={`Values of ${what}`}
                  placeholder="The values there are, one on each line. Optional."
                  value={draft.values}
                  spellCheck={false}
                  onChange={(event) => update(draft.draftId)({ values: event.target.value })}
                />
              </Line>
            )}
            <Description draft={draft} what={what} span={4} update={update(draft.draftId)} />
          </tbody>
        )
      })}
    </Drafts>
  )
}
