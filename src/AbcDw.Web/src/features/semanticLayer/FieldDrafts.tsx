import type { ReactNode } from 'react'
import type { ValueKind } from '../../api/semantic'
import { ArrowDownIcon, ArrowUpIcon, PlusIcon, TrashIcon } from '../../components/icons'
import {
  anEntity,
  blankAttribute,
  blankEntityField,
  blankRelation,
  blankSaid,
  blankSegment,
  type AttributeDraft,
  type EntityFieldDraft,
  type EntityFieldType,
  type RelationDraft,
  type SaidDraft,
  type SaidFieldType,
  type SegmentDraft,
} from './drafts'
import { ColumnChoice } from './MappingFields'
import { formsOf, formsWord, kindWord, offeredForms, valueKinds } from './words'

// The fields of a definition as a form holds them: a table with a row to fill in for each
// field, what does not fit a cell on lines of their own under it, and a button that adds a
// field. A field says what it is and where it comes from in the same row: the column of the
// dataset it is read from, or the formula that works it out. The form of an entity has one
// table for its fields and one for what it says of all its things, where each row chooses
// its type and can be moved up and down. The form of a population has a table for each type.

/** The dataset a form reads from: its columns, and whether one is chosen at all. */
export interface Reading {
  hasDataset: boolean
  columns: { name: string; dataKind: string }[]
}

/** The choice of the column a field is read from, which waits for a dataset to be chosen. */
function Column({ what, value, reading, onChoose }: { what: string; value: string; reading: Reading; onChoose: (column: string) => void }) {
  return (
    <ColumnChoice
      label={`Column of ${what}`}
      columns={reading.columns}
      value={value}
      none={reading.hasDataset ? 'Not read' : 'No dataset'}
      disabled={!reading.hasDataset}
      onChoose={onChoose}
    />
  )
}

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
  ordered = false,
  children,
}: {
  legend: string
  hint?: string
  none: string
  addLabel: string
  onAdd: () => void
  /** The headings after ID and Name, and before the one over what removes a field. */
  head: ReactNode
  /** Whether each row starts with what moves it up and down. */
  ordered?: boolean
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
              {ordered && (
                <th scope="col" className="for-move">
                  <span className="visually-hidden">Order</span>
                </th>
              )}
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

/** What moves a field one place up or down among the others. */
function Move({ what, isFirst, isLast, onMove }: { what: string; isFirst: boolean; isLast: boolean; onMove: (by: -1 | 1) => void }) {
  return (
    <td className="move">
      <button type="button" className="icon-button" aria-label={`Move ${what} up`} title="Move up" disabled={isFirst} onClick={() => onMove(-1)}>
        <ArrowUpIcon />
      </button>
      <button type="button" className="icon-button" aria-label={`Move ${what} down`} title="Move down" disabled={isLast} onClick={() => onMove(1)}>
        <ArrowDownIcon />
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

/** A line under a field that says something of it and asks nothing, such as the dataset a relation is linked to. */
function Note({ label, span, children }: { label: string; span: number; children: ReactNode }) {
  return (
    <tr className="under linked">
      <td colSpan={span}>
        <span className="under-label">{label}</span>
        {children}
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
    <Line label="Formula" span={span}>
      <input
        type="text"
        className="mono"
        aria-label={`Formula of ${what}`}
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

function Chooser({ label, value, choices, onChoose, none = 'Choose…' }: { label: string; value: string; choices: Choice[]; onChoose: (id: string) => void; none?: string }) {
  // What is named and is not there to choose, such as something that was removed since, is still shown.
  const shown = value === '' || choices.some((choice) => choice.id === value) ? choices : [...choices, { id: value, label: value }]
  return (
    <select aria-label={label} value={value} onChange={(event) => onChoose(event.target.value)}>
      <option value="">{none}</option>
      {shown.map((choice) => (
        <option key={choice.id} value={choice.id}>
          {choice.label}
        </option>
      ))}
    </select>
  )
}

/** The way to change one of the drafts of a list, to take one out, and to move one a place up or down. */
function changing<T extends Draft>(drafts: T[], onChange: (drafts: T[]) => void) {
  return {
    update: (draftId: number) => (change: Partial<T>) =>
      onChange(drafts.map((draft) => (draft.draftId === draftId ? { ...draft, ...change } : draft))),
    remove: (draftId: number) => () => onChange(drafts.filter((draft) => draft.draftId !== draftId)),
    move: (draftId: number) => (by: -1 | 1) => {
      const from = drafts.findIndex((draft) => draft.draftId === draftId)
      const to = from + by
      if (from < 0 || to < 0 || to >= drafts.length) return
      const moved = [...drafts]
      ;[moved[from], moved[to]] = [moved[to], moved[from]]
      onChange(moved)
    },
  }
}

const entityFieldTypes: { type: EntityFieldType; label: string }[] = [
  { type: 'attribute', label: 'Attribute' },
  { type: 'relation', label: 'Relation' },
  { type: 'population', label: 'Population' },
]

/**
 * The fields of an entity, of every type in one table, in the order they are shown in. A row
 * chooses its type, and the rest of it follows from that. An attribute holds a kind of value
 * and is read from a column or worked out by a formula. A relation leads to one thing of an
 * entity and is read from the column that holds its key, which links it to the dataset of that
 * entity. A population leads to many, each of which leads back through a relation field of
 * its own, and has no column: it is linked to the dataset of those members.
 */
export function EntityFieldDrafts({
  drafts,
  onChange,
  entities,
  populations,
  relationsOf,
  reading,
  linkedTo,
  linkedBack,
}: {
  drafts: EntityFieldDraft[]
  onChange: (drafts: EntityFieldDraft[]) => void
  /** The entities a relation field can lead to. */
  entities: Choice[]
  /** The populations a population field can lead to. */
  populations: Choice[]
  /** The relation fields that lead back from the members of a population to the entity. */
  relationsOf: (population: string) => Choice[]
  /** The dataset the fields are read from. */
  reading: Reading
  /** The dataset of the entity a relation field leads to, in words. */
  linkedTo: (entity: string) => ReactNode
  /** The dataset of the members of a population, and how they lead back through a relation field, in words. */
  linkedBack: (population: string, relation: string) => ReactNode
}) {
  const { update, remove, move } = changing(drafts, onChange)
  const span = 7
  return (
    <Drafts
      legend="Entity fields"
      hint="What is known of each one. An attribute is a value, read from a column of the dataset or worked out by a formula. A relation leads to one thing of an entity, such as the customer of an order: its column holds the key of that thing. A population leads to many, such as the orders of a customer. Tick Key for what tells one from another: a key field is read from a column. The arrows move a field up and down."
      none="It has no field yet."
      addLabel="Add field"
      onAdd={() => onChange([...drafts, blankEntityField()])}
      ordered
      head={
        <>
          <th scope="col" className="for-type">
            Type
          </th>
          <th scope="col" className="for-holds">
            Holds
          </th>
          <th scope="col" className="for-key">
            Key
          </th>
          <th scope="col" className="for-column">
            From
          </th>
        </>
      }
    >
      {drafts.map((draft, index) => {
        const what = `entity field ${index + 1}`
        const change = update(draft.draftId)
        // A field has one source: what a formula works out is not read from a column too.
        const notRead =
          draft.type !== 'attribute'
            ? null
            : draft.expression.trim() !== ''
              ? 'Worked out by its formula'
              : draft.forms !== ''
                ? 'A list or a map is not read yet'
                : null
        return (
          <tbody key={draft.draftId}>
            <tr>
              <Move what={what} isFirst={index === 0} isLast={index === drafts.length - 1} onMove={move(draft.draftId)} />
              <Naming draft={draft} what={what} update={change} />
              <td>
                <select
                  aria-label={`Type of ${what}`}
                  value={draft.type}
                  // What a field leads to is an entity for one type and a population for the other, so it is chosen again.
                  onChange={(event) => change({ type: event.target.value as EntityFieldType, target: '', relation: '' })}
                >
                  {entityFieldTypes.map((each) => (
                    <option key={each.type} value={each.type}>
                      {each.label}
                    </option>
                  ))}
                </select>
              </td>
              <td>
                {draft.type === 'attribute' ? (
                  <div className="pair">
                    <KindChoice kind={draft.kind} kinds={valueKinds} what={what} onChoose={(kind) => change({ kind })} />
                    <FormsChoice forms={draft.forms} what={what} onChoose={(forms) => change({ forms })} />
                  </div>
                ) : draft.type === 'relation' ? (
                  <Chooser label={`Entity that ${what} leads to`} value={draft.target} choices={entities} none="Choose an entity…" onChoose={(target) => change({ target })} />
                ) : (
                  <Chooser
                    label={`Population that ${what} leads to`}
                    value={draft.target}
                    choices={populations}
                    none="Choose a population…"
                    onChoose={(target) => {
                      // When only one relation field leads back, that is the one.
                      const back = relationsOf(target)
                      change({ target, relation: back.length === 1 ? back[0].id : '' })
                    }}
                  />
                )}
              </td>
              <td className="check">
                {draft.type !== 'population' && (
                  <input
                    type="checkbox"
                    aria-label={`${what[0].toUpperCase()}${what.slice(1)} is part of the key`}
                    checked={draft.isKey}
                    onChange={(event) => change({ isKey: event.target.checked })}
                  />
                )}
              </td>
              <td>
                {draft.type === 'population' ? (
                  <Chooser
                    label={`Relation field that leads back to ${what}`}
                    value={draft.relation}
                    choices={relationsOf(draft.target)}
                    none="Led back by…"
                    onChoose={(relation) => change({ relation })}
                  />
                ) : notRead === null ? (
                  <Column what={what} value={draft.column} reading={reading} onChoose={(column) => change({ column })} />
                ) : (
                  <span className="muted">{notRead}</span>
                )}
              </td>
              <Remove what={what} onRemove={remove(draft.draftId)} />
            </tr>
            {draft.type === 'attribute' && (
              <Expression
                value={draft.expression}
                what={what}
                placeholder="How it is worked out for each one, such as orders.total-amount or multiply(quantity, unit-price). Left empty, it is read from a column."
                span={span}
                onChange={(expression) => change({ expression })}
              />
            )}
            {draft.type === 'relation' && draft.target !== '' && (
              <Note label="Linked to" span={span}>
                {linkedTo(draft.target)}
              </Note>
            )}
            {draft.type === 'population' && draft.target !== '' && (
              <Note label="Linked to" span={span}>
                {linkedBack(draft.target, draft.relation)}
              </Note>
            )}
            <Description draft={draft} what={what} span={span} update={change} />
          </tbody>
        )
      })}
    </Drafts>
  )
}

const saidFieldTypes: { type: SaidFieldType; label: string }[] = [
  { type: 'segment', label: 'Segment' },
  { type: 'attribute', label: 'Attribute' },
]

/**
 * What an entity says of all its things together, of both types in one table, in the order it
 * is shown in. A segment is what they are told apart by: a field of each one, or a formula
 * over its fields. An attribute is a value worked out over them, such as how many there are.
 * Every population of the entity has these fields too. They have no column: an entity has no
 * dataset that holds them worked out.
 */
export function SaidDrafts({
  drafts,
  onChange,
  entities,
}: {
  drafts: SaidDraft[]
  onChange: (drafts: SaidDraft[]) => void
  /** The entities whose things they can be told apart by. */
  entities: Choice[]
}) {
  const { update, remove, move } = changing(drafts, onChange)
  // Nothing can be told apart by JSON, which is never looked into.
  const segmentKinds = valueKinds.filter((kind) => kind !== 'json')
  const span = 5
  return (
    <Drafts
      legend="Population fields"
      hint="What is said of all of them together, and of every population of them. A segment is what they are told apart by, such as the status of an order: its formula says what each one has for it, which can be a part of a date or where it ranks among the others, as decile(amount) does. An attribute is a value worked out over them, such as count() or sum(amount)."
      none="Nothing is said of all of them yet."
      addLabel="Add population field"
      onAdd={() => onChange([...drafts, blankSaid()])}
      ordered
      head={
        <>
          <th scope="col" className="for-type">
            Type
          </th>
          <th scope="col" className="for-holds wide">
            Holds
          </th>
        </>
      }
    >
      {drafts.map((draft, index) => {
        const what = `population field ${index + 1}`
        const change = update(draft.draftId)
        return (
          <tbody key={draft.draftId}>
            <tr>
              <Move what={what} isFirst={index === 0} isLast={index === drafts.length - 1} onMove={move(draft.draftId)} />
              <Naming draft={draft} what={what} update={change} />
              <td>
                <select
                  aria-label={`Type of ${what}`}
                  value={draft.type}
                  onChange={(event) => {
                    const type = event.target.value as SaidFieldType
                    // An attribute holds a kind of value: only a segment tells apart by the things of an entity.
                    change({ type, holds: type === 'attribute' && draft.holds === anEntity ? 'text' : draft.holds })
                  }}
                >
                  {saidFieldTypes.map((each) => (
                    <option key={each.type} value={each.type}>
                      {each.label}
                    </option>
                  ))}
                </select>
              </td>
              <td>
                {draft.type === 'attribute' ? (
                  <div className="pair">
                    <KindChoice
                      kind={draft.holds === anEntity ? 'text' : draft.holds}
                      kinds={valueKinds}
                      what={what}
                      onChoose={(holds) => change({ holds })}
                    />
                    <FormsChoice forms={draft.forms} what={what} onChoose={(forms) => change({ forms })} />
                  </div>
                ) : (
                  <div className="pair">
                    <select
                      aria-label={`What ${what} tells apart by`}
                      value={draft.holds}
                      onChange={(event) => change({ holds: event.target.value as SaidDraft['holds'] })}
                    >
                      {segmentKinds.map((kind) => (
                        <option key={kind} value={kind}>
                          {kindWord(kind)}
                        </option>
                      ))}
                      {/* A kind that a segment cannot have, chosen while the field was an attribute, is shown until another is chosen. */}
                      {draft.holds === 'json' && <option value="json">{kindWord('json')}</option>}
                      <option value={anEntity}>An entity</option>
                    </select>
                    {draft.holds === anEntity && (
                      <Chooser label={`Entity of ${what}`} value={draft.target} choices={entities} none="Choose an entity…" onChoose={(target) => change({ target })} />
                    )}
                  </div>
                )}
              </td>
              <Remove what={what} onRemove={remove(draft.draftId)} />
            </tr>
            <Expression
              value={draft.expression}
              what={what}
              placeholder={
                draft.type === 'segment'
                  ? 'What each one has for it, such as status, customer.country, year(ordered-on), or decile(amount).'
                  : 'How it is worked out over them, such as count() or sum(amount).'
              }
              span={span}
              onChange={(expression) => change({ expression })}
            />
            {draft.type === 'segment' && draft.holds !== anEntity && (
              <Line label="Values" span={span}>
                <textarea
                  rows={2}
                  aria-label={`Values of ${what}`}
                  placeholder="The values there are, one on each line. Optional."
                  value={draft.values}
                  spellCheck={false}
                  onChange={(event) => change({ values: event.target.value })}
                />
              </Line>
            )}
            <Description draft={draft} what={what} span={span} update={change} />
          </tbody>
        )
      })}
    </Drafts>
  )
}

/**
 * The fields of a population that hold values: what is said of all the members together. Each
 * says the formula that works it out, or the column of the dataset that holds it worked out.
 */
export function AttributeDrafts({
  drafts,
  onChange,
  reading,
}: {
  drafts: AttributeDraft[]
  onChange: (drafts: AttributeDraft[]) => void
  /** The dataset the fields are read from. */
  reading: Reading
}) {
  const { update, remove } = changing(drafts, onChange)
  return (
    <Drafts
      legend="Attribute fields"
      hint="What is said of all the members together, such as how many there are. A formula says how it is worked out, and one without is read from a column of the dataset."
      none="Nothing is said of all the members yet."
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
          <th scope="col" className="for-column">
            Column
          </th>
        </>
      }
    >
      {drafts.map((draft, index) => {
        const what = `attribute field ${index + 1}`
        // A field has one source: what a formula works out is not read from a column too.
        const notRead =
          draft.expression.trim() !== '' ? 'Worked out by its formula' : draft.forms !== '' ? 'A list or a map is not read yet' : null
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
              <td>
                {notRead === null ? (
                  <Column what={what} value={draft.column} reading={reading} onChoose={(column) => update(draft.draftId)({ column })} />
                ) : (
                  <span className="muted">{notRead}</span>
                )}
              </td>
              <Remove what={what} onRemove={remove(draft.draftId)} />
            </tr>
            <Expression
              value={draft.expression}
              what={what}
              placeholder="How it is worked out, such as sum(amount). Left empty, it is read from a column."
              span={5}
              onChange={(expression) => update(draft.draftId)({ expression })}
            />
            <Description draft={draft} what={what} span={5} update={update(draft.draftId)} />
          </tbody>
        )
      })}
    </Drafts>
  )
}

/** The fields of a population that lead to things of an entity, said of all the members together, with the form they are held in. */
export function RelationDrafts({
  drafts,
  onChange,
  entities,
}: {
  drafts: RelationDraft[]
  onChange: (drafts: RelationDraft[]) => void
  /** The entities a field can lead to. */
  entities: Choice[]
}) {
  const { update, remove } = changing(drafts, onChange)
  return (
    <Drafts
      legend="Relation fields"
      hint="Things of an entity that are said of all the members together, such as the top customers."
      none="No things are said of all the members yet."
      addLabel="Add relation field"
      onAdd={() => onChange([...drafts, blankRelation()])}
      head={
        <>
          <th scope="col" className="for-target">
            Leads to
          </th>
          <th scope="col" className="for-kind">
            Form
          </th>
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
              <td>
                <FormsChoice forms={draft.forms} what={what} onChoose={(forms) => update(draft.draftId)({ forms })} />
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
  reading,
}: {
  drafts: SegmentDraft[]
  onChange: (drafts: SegmentDraft[]) => void
  /** The entities whose things members can be told apart by. */
  entities: Choice[]
  /** The dataset that holds what the population says worked out. */
  reading: Reading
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
          <th scope="col" className="for-column">
            Column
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
              <td>
                <Column what={what} value={draft.column} reading={reading} onChoose={(column) => update(draft.draftId)({ column })} />
              </td>
              <Remove what={what} onRemove={remove(draft.draftId)} />
            </tr>
            <Expression
              value={draft.expression}
              what={what}
              placeholder="What a member has for it, such as status, customer.country, year(ordered-on), or decile(amount). Optional."
              span={5}
              onChange={(expression) => update(draft.draftId)({ expression })}
            />
            {draft.column !== '' && (
              <Line label="All members" span={5}>
                <input
                  type="text"
                  aria-label={`What marks all members in ${what}`}
                  placeholder="What the column holds in a row about all members. Left empty, an empty column."
                  value={draft.all}
                  autoComplete="off"
                  spellCheck={false}
                  onChange={(event) => update(draft.draftId)({ all: event.target.value })}
                />
              </Line>
            )}
            {draft.holds !== anEntity && (
              <Line label="Values" span={5}>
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
            <Description draft={draft} what={what} span={5} update={update(draft.draftId)} />
          </tbody>
        )
      })}
    </Drafts>
  )
}
