import type { ReactNode } from 'react'
import type { ValueKind } from '../../api/semantic'
import { ArrowDownIcon, ArrowUpIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { anEntity, blankEntityField, blankSaid, type EntityFieldDraft, type EntityFieldType, type SaidDraft, type SaidFieldType } from './drafts'
import { ColumnChoice } from './MappingFields'
import { formsOf, formsWord, kindWord, offeredForms, valueKinds } from './words'

// The fields of a definition as a form holds them: a table with a row to fill in for each
// field, what does not fit a cell on lines of their own under it, and a button that adds a
// field. A field says what it is and where it comes from in the same row: the column of the
// dataset it is read from, or the formula that works it out. The form of a population has one
// table for the fields of each entity and one for what it says of all of them, its segments,
// subsets, and attributes, where each row chooses its type and can be moved up and down.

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

/** Something to choose in a list, such as a field. */
export interface Choice {
  id: string
  label: string
}

/**
 * A population a field can lead to, with both of its IDs and what it goes by: a field that
 * leads to one entity of it names its singular ID, and one that leads to many its plural ID.
 * An ID is empty while the form that is defining the population has none typed yet.
 */
export interface PopulationChoice {
  singularId: string
  pluralId: string
  /** What one of them is called. */
  one: string
  /** What all of them are called together. */
  all: string
}

/** The populations to choose among where one entity is led to: each by its singular ID and what one of them is called. */
const leadingToOne = (populations: PopulationChoice[]): Choice[] =>
  populations.filter((each) => each.singularId !== '').map((each) => ({ id: each.singularId, label: each.one }))

/** The populations to choose among where many are led to: each by its plural ID and what all of them are called. */
const leadingToMany = (populations: PopulationChoice[]): Choice[] =>
  populations.filter((each) => each.pluralId !== '').map((each) => ({ id: each.pluralId, label: each.all }))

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

function Expression({
  value,
  what,
  placeholder,
  span,
  onChange,
}: {
  value: string
  what: string
  placeholder: string
  span: number
  onChange: (value: string) => void
}) {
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

/**
 * What stands for a formula in the choice of the relation field that leads back to a population
 * field. It is no ID, which holds no sign, so it is none of the relation fields beside it.
 */
const byFormula = '='

const entityFieldTypes: { type: EntityFieldType; label: string }[] = [
  { type: 'attribute', label: 'Attribute' },
  { type: 'relation', label: 'Relation' },
  { type: 'population', label: 'Population' },
]

/**
 * The fields of each entity of a population, of every type in one table, in the order they
 * are shown in. A row chooses its type, and the rest of it follows from that. An attribute
 * holds a kind of value and is read from a column or worked out by a formula. A relation
 * leads to one entity of a population and is read from the column that holds its key, which
 * links it to the dataset of that population. A population leads to many entities of a
 * population, each of which leads back through a relation field of its own, and has no
 * column: it is linked to the dataset of that population, and leads to all of them. In place
 * of a relation field that leads back, a formula says which entities it leads to: all or
 * some of what another population field leads to.
 */
export function EntityFieldDrafts({
  drafts,
  onChange,
  populations,
  relationsOf,
  reading,
  linkedTo,
  linkedBack,
}: {
  drafts: EntityFieldDraft[]
  onChange: (drafts: EntityFieldDraft[]) => void
  /** The populations a field can lead to: a relation field to one entity of one, and a population field to many. */
  populations: PopulationChoice[]
  /** The relation fields of a population, named by its plural ID, that lead back to the population of the form. */
  relationsOf: (pluralId: string) => Choice[]
  /** The dataset the fields are read from. */
  reading: Reading
  /** The dataset of the population a relation field leads to, which the field names by its singular ID, in words. */
  linkedTo: (singularId: string) => ReactNode
  /** The dataset of the population a population field leads to, which the field names by its plural ID, and how its entities lead back through a relation field, in words. */
  linkedBack: (pluralId: string, relation: string) => ReactNode
}) {
  const { update, remove, move } = changing(drafts, onChange)
  const span = 7
  // What a field leads to as another type of field names it: one entity of a population by its singular ID, and many
  // by its plural ID. No ID of one population is an ID of another, so either ID finds the population that was chosen.
  const targetAs = (type: EntityFieldType, target: string) => {
    if (type === 'attribute') return target
    const led = populations.find((each) => target !== '' && (each.singularId === target || each.pluralId === target))
    return led === undefined ? '' : type === 'population' ? led.pluralId : led.singularId
  }
  return (
    <Drafts
      legend="Entity fields"
      hint="What is known of each one. An attribute is a value, read from a column of the dataset or worked out by a formula. A relation leads to one entity of a population, such as the customer of an order: its column holds the key of that one. A population leads to many entities of a population, such as the orders of a customer, or by a formula to some of what another such field leads to, such as the open orders, written orders.where(is-open). Tick Key for what tells one from another: a key field is read from a column. The arrows move a field up and down."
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
                  onChange={(event) => {
                    // What it leads to stays, named as the type names it. For many, the relation field that leads back
                    // is the one there is when there is one.
                    const type = event.target.value as EntityFieldType
                    const target = targetAs(type, draft.target)
                    const back = type === 'population' ? relationsOf(target) : []
                    change({ type, target, relation: back.length === 1 ? back[0].id : '' })
                  }}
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
                  <Chooser
                    label={`Population that ${what} leads to one of`}
                    value={draft.target}
                    choices={leadingToOne(populations)}
                    none="Choose a population…"
                    onChoose={(target) => change({ target })}
                  />
                ) : (
                  <Chooser
                    label={`Population that ${what} leads to many of`}
                    value={draft.target}
                    choices={leadingToMany(populations)}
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
                    value={draft.byFormula ? byFormula : draft.relation}
                    choices={[...relationsOf(draft.target), { id: byFormula, label: 'A formula' }]}
                    none="Led back by…"
                    onChoose={(chosen) =>
                      change(chosen === byFormula ? { byFormula: true, relation: '' } : { byFormula: false, relation: chosen })
                    }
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
                {linkedBack(draft.target, draft.byFormula ? '' : draft.relation)}
              </Note>
            )}
            {draft.type === 'population' && draft.byFormula && (
              <Expression
                value={draft.expression}
                what={what}
                placeholder={'Which entities it leads to, taken of another field that leads to many, such as orders.where(equals(status, "open")) or orders.open-orders.'}
                span={span}
                onChange={(expression) => change({ expression })}
              />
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
  { type: 'subset', label: 'Subset' },
  { type: 'attribute', label: 'Attribute' },
]

/**
 * What a population says of all its entities together, of every type in one table, in the
 * order it is shown in. A segment is what they are told apart by: a field of each one, or a
 * formula over its fields. A subset is some of them, such as the open ones, said once and
 * taken of whichever of them are asked. An attribute is a value worked out over them, such as
 * how many there are. Each is worked out over whichever of them are asked: all, those of a
 * row, or those a filter lets in. They have no column: a formula works each out.
 */
export function SaidDrafts({
  drafts,
  onChange,
  populations,
}: {
  drafts: SaidDraft[]
  onChange: (drafts: SaidDraft[]) => void
  /** The populations whose entities they can be told apart by. A segment names one by its singular ID. */
  populations: PopulationChoice[]
}) {
  const { update, remove, move } = changing(drafts, onChange)
  // Nothing can be told apart by JSON, which is never looked into.
  const segmentKinds = valueKinds.filter((kind) => kind !== 'json')
  const span = 5
  return (
    <Drafts
      legend="Population fields"
      hint="What is said of all of them together. A segment is what they are told apart by, such as the status of an order: its formula says what each one has for it, which can be a part of a date or where it ranks among the others, as decile(amount) does. A subset is some of them, such as the open orders: its formula takes them of the members at hand, as members().where(is-open) does. An attribute is a value worked out over them, such as members().count() or members().sum(amount), over a subset as members().open-orders.count(), or a formula of such values, as divide(total-amount, order-count) is."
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
                    // An attribute holds a kind of value: only a segment tells apart by the entities of a population.
                    // A subset holds some of the entities themselves, and what was chosen for another type stays as it was.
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
                {draft.type === 'subset' ? (
                  <span className="muted">Some of them</span>
                ) : draft.type === 'attribute' ? (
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
                      <Chooser
                        label={`Population of ${what}`}
                        value={draft.target}
                        choices={leadingToOne(populations)}
                        none="Choose a population…"
                        onChoose={(target) => change({ target })}
                      />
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
                  : draft.type === 'subset'
                    ? 'Which of them it holds, taken of the members at hand, such as members().where(is-open) or members().where(greater-than(amount, 100)).'
                    : 'How it is worked out over them, such as members().count() or members().sum(amount).'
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
