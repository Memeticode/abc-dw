import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { pluralLabelOf, savePopulation, semanticKeys, type Population, type SemanticLayer, type ValueKind } from '../../api/semantic'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { entityFieldsOf, orderToSave, saidFieldsOf } from './fieldOrder'
import { FormulaHelp } from './FormulaHelp'
import { kindWord, valueKinds } from './words'

/** A field of each entity that a population field can be of: what it holds, or the singular ID of the population it leads to one entity of. */
interface Of {
  id: string
  kind?: ValueKind
  target?: string
}

/**
 * What a population field can be, as the form offers it: whether it is said of all of them
 * together, is some of them, or tells them apart, what it says, which entity fields it can be
 * of, the formula that works it out, and the kind of value that gives. Another is added here.
 * The last of each type is a formula that is typed, for whatever the others do not say.
 */
interface FieldKind {
  id: string
  label: string
  type: 'attribute' | 'subset' | 'segment'
  says: string
  /** Which entity fields it can be of. Left out, it is of no field, as a count is. */
  takes?: (field: Of) => boolean
  /** The formula the form writes, of the field chosen. Left out where the formula is typed. */
  formula?: (field: string) => string
  /** For a formula that is typed: one to show as an example, and the kind of value offered first, where it gives a value. */
  typed?: { example: string; kind?: ValueKind }
  /** The kind of value it gives. Left out, what the field it is of holds, or what is chosen for a typed formula. */
  gives?: ValueKind
}

const isNumber = (field: Of) => field.kind === 'integer' || field.kind === 'number'
const isCondition = (field: Of) => field.kind === 'boolean'
const isDate = (field: Of) => field.kind === 'date' || field.kind === 'dateTime'
const isOrdered = (field: Of) => isNumber(field) || isDate(field)

const kinds: FieldKind[] = [
  { id: 'count', label: 'Count', type: 'attribute', says: 'How many there are.', formula: () => 'members().count()', gives: 'integer' },
  {
    id: 'sum',
    label: 'Sum of a field',
    type: 'attribute',
    says: 'What a number each one has comes to added up.',
    takes: isNumber,
    formula: (field) => `members().sum(${field})`,
  },
  {
    id: 'average',
    label: 'Average of a field',
    type: 'attribute',
    says: 'The average of a number each one has.',
    takes: isNumber,
    formula: (field) => `members().average(${field})`,
    gives: 'number',
  },
  {
    id: 'minimum',
    label: 'Smallest of a field',
    type: 'attribute',
    says: 'The smallest or earliest of what each one has for a field.',
    takes: isOrdered,
    formula: (field) => `members().minimum(${field})`,
  },
  {
    id: 'maximum',
    label: 'Largest of a field',
    type: 'attribute',
    says: 'The largest or latest of what each one has for a field.',
    takes: isOrdered,
    formula: (field) => `members().maximum(${field})`,
  },
  {
    id: 'attribute-formula',
    label: 'A formula',
    type: 'attribute',
    says: 'Whatever a formula works out over all of them. What is made of them says so with members(), which stands for whichever of them are asked: members().sum(amount), or members().where(is-open).count() for some of them. A name between the brackets is a field of each one. A name that stands alone is another field said of all of them together, so a formula can set several of those beside each other.',
    typed: { example: 'divide(total-amount, order-count)', kind: 'number' },
  },
  {
    id: 'where-field',
    label: 'Those a field holds for',
    type: 'subset',
    says: 'Those of them for which a field that is true or false is true, such as the open ones.',
    takes: isCondition,
    formula: (field) => `members().where(${field})`,
  },
  {
    id: 'subset-formula',
    label: 'A formula',
    type: 'subset',
    says: 'Those of them a formula takes. It starts from members(), which stands for whichever of them are asked, and takes those a condition about one of them holds for, or some of another subset.',
    typed: { example: 'members().where(equals(status, "open"))' },
  },
  {
    id: 'field',
    label: 'A field',
    type: 'segment',
    says: 'They are told apart by what each one has for a field, such as its status.',
    takes: () => true,
    formula: (field) => field,
  },
  {
    id: 'year',
    label: 'Year of a date',
    type: 'segment',
    says: 'They are told apart by the year of a date each one has.',
    takes: isDate,
    formula: (field) => `year(${field})`,
    gives: 'integer',
  },
  {
    id: 'month',
    label: 'Month of a date',
    type: 'segment',
    says: 'They are told apart by the month of a date each one has, from 1 to 12.',
    takes: isDate,
    formula: (field) => `month(${field})`,
    gives: 'integer',
  },
  {
    id: 'quartile',
    label: 'Quartile of a field',
    type: 'segment',
    says: 'They are told apart by the quarter each one falls in when they are put in the order of a field: 1 for the smallest, and 4 for the largest where there are four or more. Fewer are one to a quarter, from 1 on.',
    takes: isOrdered,
    formula: (field) => `quartile(${field})`,
    gives: 'integer',
  },
  {
    id: 'decile',
    label: 'Decile of a field',
    type: 'segment',
    says: 'They are told apart by the tenth each one falls in when they are put in the order of a field: 1 for the smallest, and 10 for the largest where there are ten or more. Fewer are one to a tenth, from 1 on.',
    takes: isOrdered,
    formula: (field) => `decile(${field})`,
    gives: 'integer',
  },
  {
    id: 'segment-formula',
    label: 'A formula',
    type: 'segment',
    says: 'They are told apart by what a formula works out for each one from its fields: a number, or a condition, which tells them apart by whether it holds.',
    typed: { example: 'greater-than(amount, 100)', kind: 'boolean' },
  },
]

/** The kinds of value a typed formula can be said to give. */
const typedKinds = valueKinds.filter((each) => each !== 'json')

/** The kinds that rank each one among the others, which the form says a word more about. */
const ranks = new Set(['quartile', 'decile'])

/** What was typed, or nothing when nothing was. */
const said = (text: string) => (text.trim() === '' ? undefined : text.trim())

/**
 * The form that adds a population field to a population: something that is said of all its
 * entities together, some of them, or what tells them apart, worked out over whichever of
 * them are asked.
 * What it says is chosen among a few, each of an entity field where it takes one, and the
 * form writes the formula. It is kept with the population, whose definition is saved whole
 * with the field added, and the rest of it and where it is read from stay as they are.
 * Whether the field holds together with everything else is for the server to say, in its own
 * words.
 */
export function PopulationFieldDialog({
  layer,
  population,
  onClose,
  onSaved,
}: {
  layer: SemanticLayer
  population: Population
  onClose: () => void
  onSaved: () => void
}) {
  const formId = useId()
  const queryClient = useQueryClient()
  const [id, setId] = useState('')
  const [name, setName] = useState('')
  const [description, setDescription] = useState('')
  const [kindId, setKindId] = useState('count')
  const [fieldId, setFieldId] = useState('')
  const [typed, setTyped] = useState('')
  const [typedKind, setTypedKind] = useState<ValueKind>('number')
  const [why, setWhy] = useState('')
  const kind = kinds.find((each) => each.id === kindId) ?? kinds[0]

  // The fields a population field can be of: those that hold one plain value, and those that lead to one entity.
  // What tells one from another comes last: it is seldom what is added up, or what they are told apart by.
  const keys = new Set(population.keyFields)
  const candidates: Of[] = entityFieldsOf(population).flatMap((field): Of[] =>
    field.type === 'attribute'
      ? field.forms.length === 0 && field.kind !== 'json'
        ? [{ id: field.id, kind: field.kind }]
        : []
      : field.type === 'relation'
        ? [{ id: field.id, target: field.target }]
        : [],
  )
  const fields = [...candidates.filter((field) => !keys.has(field.id)), ...candidates.filter((field) => keys.has(field.id))]
  const offered = (of: FieldKind) => (of.takes === undefined ? [] : fields.filter(of.takes))
  const choices = offered(kind)
  const chosen = choices.find((field) => field.id === fieldId) ?? choices[0]
  const formula = kind.formula === undefined ? typed.trim() : kind.formula(chosen?.id ?? '')

  const choose = (next: string) => {
    setKindId(next)
    const to = kinds.find((each) => each.id === next) ?? kinds[0]
    // A field that the kind chosen cannot be of gives way to the first it can.
    const can = offered(to)
    if (!can.some((field) => field.id === fieldId)) {
      setFieldId(can[0]?.id ?? '')
    }

    // A formula that is typed starts as the kind of value such a formula mostly gives.
    if (to.typed?.kind !== undefined) {
      setTypedKind(to.typed.kind)
    }
  }

  const save = useMutation({
    mutationFn: () => {
      const named = { id: id.trim(), name: said(name), description: said(description) }
      const gives = kind.typed !== undefined ? typedKind : (kind.gives ?? chosen?.kind ?? 'text')
      const segments = [
        ...population.populationSegmentFields,
        ...(kind.type !== 'segment'
          ? []
          : chosen?.target !== undefined
            ? [{ ...named, target: chosen.target, expression: formula, values: [] }]
            : [{ ...named, kind: gives, expression: formula, values: [] }]),
      ]
      // A subset holds entities of the population that says it, which it names by its plural ID.
      const subsets = [
        ...(population.populationSubsetFields ?? []),
        ...(kind.type === 'subset' ? [{ ...named, target: population.pluralId, expression: formula }] : []),
      ]
      const attributes = [
        ...population.populationAttributeFields,
        ...(kind.type === 'attribute' ? [{ ...named, kind: gives, forms: [], expression: formula }] : []),
      ]
      return savePopulation(
        {
          ...population,
          populationSegmentFields: segments,
          // The list is left out where there is no subset, so that such a population is written as it always was.
          populationSubsetFields: subsets.length > 0 ? subsets : undefined,
          populationAttributeFields: attributes,
          // The new field comes last, which is said where that is not one type after the other.
          populationFieldOrder: orderToSave(
            [...saidFieldsOf(population).map((field) => field.id), named.id],
            [...segments, ...subsets, ...attributes].map((field) => field.id),
          ),
        },
        // Where the population is read from is said again as it is, so that it stays.
        layer.populationMappings.find((each) => each.population === population.pluralId) ?? null,
        why,
      )
    },
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: semanticKeys.layer })
      onSaved()
    },
  })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    save.mutate()
  }

  return (
    <Dialog title={`New population field of ${pluralLabelOf(population)}`} onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <div className="field-row even">
            <div className="field">
              <label htmlFor={`${formId}-id`}>ID</label>
              <input
                id={`${formId}-id`}
                type="text"
                className="mono"
                value={id}
                autoFocus
                autoComplete="off"
                spellCheck={false}
                placeholder="order-count"
                onChange={(event) => setId(event.target.value)}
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
                value={name}
                maxLength={200}
                autoComplete="off"
                placeholder="Number of orders"
                onChange={(event) => setName(event.target.value)}
              />
            </div>
          </div>
          <p className="field-hint after-row">
            Lower-case letters, digits, underscores, and hyphens. No two population fields have the same ID.
          </p>

          <div className="field-row even">
            <div className="field">
              <label htmlFor={`${formId}-kind`}>What it says</label>
              <select id={`${formId}-kind`} value={kindId} onChange={(event) => choose(event.target.value)}>
                {(
                  [
                    ['attribute', 'Of all of them together'],
                    ['subset', 'Some of them'],
                    ['segment', 'Tells them apart'],
                  ] as const
                ).map(([type, heading]) => (
                  <optgroup key={type} label={heading}>
                    {kinds
                      .filter((each) => each.type === type)
                      .map((each) => (
                        // What takes a field is offered where there is an entity field it can be of.
                        <option key={each.id} value={each.id} disabled={each.takes !== undefined && offered(each).length === 0}>
                          {each.label}
                        </option>
                      ))}
                  </optgroup>
                ))}
              </select>
            </div>
            {kind.takes !== undefined && (
              <div className="field">
                <label htmlFor={`${formId}-of`}>Field</label>
                <select id={`${formId}-of`} value={chosen?.id ?? ''} onChange={(event) => setFieldId(event.target.value)}>
                  {choices.map((field) => (
                    <option key={field.id} value={field.id}>
                      {field.id}
                    </option>
                  ))}
                </select>
              </div>
            )}
            {kind.typed?.kind !== undefined && (
              <div className="field">
                <label htmlFor={`${formId}-gives`}>Kind</label>
                <select id={`${formId}-gives`} value={typedKind} onChange={(event) => setTypedKind(event.target.value as ValueKind)}>
                  {typedKinds.map((each) => (
                    <option key={each} value={each}>
                      {kindWord(each)}
                    </option>
                  ))}
                </select>
              </div>
            )}
          </div>
          {kind.typed !== undefined && (
            <div className="field">
              <label htmlFor={`${formId}-formula`}>Formula</label>
              <input
                id={`${formId}-formula`}
                type="text"
                className="mono"
                value={typed}
                autoComplete="off"
                spellCheck={false}
                placeholder={kind.typed.example}
                onChange={(event) => setTyped(event.target.value)}
              />
            </div>
          )}
          <p className="field-hint after-row">
            {kind.says}{' '}
            {kind.typed === undefined && (
              <>
                Its formula is <span className="mono">{formula}</span>.{' '}
              </>
            )}
            {kind.type === 'attribute' ? (
              `It is worked out over whichever ${pluralLabelOf(population)} are asked: all of them, those of a row, or those a filter lets in.`
            ) : kind.type === 'subset' ? (
              <>
                It is taken of whichever {pluralLabelOf(population)} are asked, and what is said of all of them is asked
                of it by writing it after it, as in{' '}
                <span className="mono">members().{id.trim() === '' ? 'open-orders' : id.trim()}.count()</span>.
              </>
            ) : ranks.has(kind.id) ? (
              `Each is ranked among those that are asked: all ${pluralLabelOf(population)}, or those a filter leaves.`
            ) : (
              `${pluralLabelOf(population)} are told apart by it wherever they are asked.`
            )}
          </p>
          {kind.typed !== undefined && <FormulaHelp of={population} populations={layer.populations} />}

          <div className="field">
            <label htmlFor={`${formId}-description`}>
              <span>Description</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-description`}
              rows={2}
              maxLength={2000}
              placeholder="What it stands for."
              value={description}
              onChange={(event) => setDescription(event.target.value)}
            />
          </div>

          <div className="field comment-field">
            <label htmlFor={`${formId}-why`}>
              <span>Why</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-why`}
              rows={2}
              maxLength={2000}
              placeholder="Why the field is added. It is kept in the history of the population."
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
            {save.isPending ? 'Saving…' : 'Add field'}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
