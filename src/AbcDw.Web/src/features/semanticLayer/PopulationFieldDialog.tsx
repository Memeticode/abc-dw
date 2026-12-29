import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { allLabelOf, saveEntity, semanticKeys, type Entity, type SemanticLayer, type ValueKind } from '../../api/semantic'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { entityFieldsOf, orderToSave, saidFieldsOf } from './fieldOrder'

/** A field of the entity that a population field can be of: what it holds, or the entity it leads to. */
interface Of {
  id: string
  kind?: ValueKind
  target?: string
}

/**
 * What a population field can be, as the form offers it: whether it is said of all of them
 * together or tells them apart, what it says, which fields of the entity it can be of, the
 * formula that works it out, and the kind of value that gives. Another is added here. Any
 * other formula is written in the form that changes the entity.
 */
interface FieldKind {
  id: string
  label: string
  type: 'attribute' | 'segment'
  says: string
  /** Which fields of the entity it can be of. Left out, it is of no field, as a count is. */
  takes?: (field: Of) => boolean
  formula: (field: string) => string
  /** The kind of value it gives. Left out, what the field it is of holds. */
  gives?: ValueKind
}

const isNumber = (field: Of) => field.kind === 'integer' || field.kind === 'number'
const isDate = (field: Of) => field.kind === 'date' || field.kind === 'dateTime'
const isOrdered = (field: Of) => isNumber(field) || isDate(field)

const kinds: FieldKind[] = [
  { id: 'count', label: 'Count', type: 'attribute', says: 'How many there are.', formula: () => 'count()', gives: 'integer' },
  {
    id: 'sum',
    label: 'Sum of a field',
    type: 'attribute',
    says: 'What a number each one has comes to added up.',
    takes: isNumber,
    formula: (field) => `sum(${field})`,
  },
  {
    id: 'average',
    label: 'Average of a field',
    type: 'attribute',
    says: 'The average of a number each one has.',
    takes: isNumber,
    formula: (field) => `average(${field})`,
    gives: 'number',
  },
  {
    id: 'minimum',
    label: 'Smallest of a field',
    type: 'attribute',
    says: 'The smallest or earliest of what each one has for a field.',
    takes: isOrdered,
    formula: (field) => `minimum(${field})`,
  },
  {
    id: 'maximum',
    label: 'Largest of a field',
    type: 'attribute',
    says: 'The largest or latest of what each one has for a field.',
    takes: isOrdered,
    formula: (field) => `maximum(${field})`,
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
]

/** The kinds that rank each one among the others, which the form says a word more about. */
const ranks = new Set(['quartile', 'decile'])

/** What was typed, or nothing when nothing was. */
const said = (text: string) => (text.trim() === '' ? undefined : text.trim())

/**
 * The form that adds a population field to an entity: something that is said of all its
 * things together, or that tells them apart, which every population of them has too, worked
 * out over its own members. What it says is chosen among a few, each of a field of the entity
 * where it takes one, and the form writes the formula. It is kept with the entity, as what the
 * entity says of its universal population, and the rest of the entity and where it is read
 * from stay as they are. Whether the field holds together with everything else is for the
 * server to say, in its own words.
 */
export function PopulationFieldDialog({
  layer,
  entity,
  onClose,
  onSaved,
}: {
  layer: SemanticLayer
  entity: Entity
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
  const [why, setWhy] = useState('')
  const kind = kinds.find((each) => each.id === kindId) ?? kinds[0]

  // The fields a population field can be of: those that hold one plain value, and those that lead to one thing.
  // What tells one from another comes last: it is seldom what is added up, or what they are told apart by.
  const keys = new Set(entity.keyFields)
  const candidates: Of[] = entityFieldsOf(entity).flatMap((field): Of[] =>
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
  const formula = kind.formula(chosen?.id ?? '')

  const choose = (next: string) => {
    setKindId(next)
    // A field that the kind chosen cannot be of gives way to the first it can.
    const can = offered(kinds.find((each) => each.id === next) ?? kinds[0])
    if (!can.some((field) => field.id === fieldId)) {
      setFieldId(can[0]?.id ?? '')
    }
  }

  const save = useMutation({
    mutationFn: () => {
      const all = entity.universalPopulation
      const named = { id: id.trim(), name: said(name), description: said(description) }
      const gives = kind.gives ?? chosen?.kind ?? 'text'
      const segments = [
        ...(all?.segmentFields ?? []),
        ...(kind.type !== 'segment'
          ? []
          : chosen?.target !== undefined
            ? [{ ...named, target: chosen.target, expression: formula, values: [] }]
            : [{ ...named, kind: gives, expression: formula, values: [] }]),
      ]
      const attributes = [
        ...(all?.attributeFields ?? []),
        ...(kind.type === 'attribute' ? [{ ...named, kind: gives, forms: [], expression: formula }] : []),
      ]
      return saveEntity(
        {
          ...entity,
          universalPopulation: {
            ...all,
            segmentFields: segments,
            attributeFields: attributes,
            // The new field comes last, which is said where that is not one type after the other.
            fieldOrder: orderToSave(
              [...saidFieldsOf(all).map((field) => field.id), named.id],
              [...segments, ...attributes].map((field) => field.id),
            ),
          },
        },
        // Where the entity is read from is said again as it is, so that it stays.
        layer.entityMappings.find((each) => each.entity === entity.id) ?? null,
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
    <Dialog title={`New population field of ${allLabelOf(entity)}`} onClose={onClose}>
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
            Lower-case letters, digits, underscores, and hyphens. No other population field of the entity, and no field
            of a population of it, has the same ID.
          </p>

          <div className="field-row even">
            <div className="field">
              <label htmlFor={`${formId}-kind`}>What it says</label>
              <select id={`${formId}-kind`} value={kindId} onChange={(event) => choose(event.target.value)}>
                {(
                  [
                    ['attribute', 'Of all of them together'],
                    ['segment', 'Tells them apart'],
                  ] as const
                ).map(([type, heading]) => (
                  <optgroup key={type} label={heading}>
                    {kinds
                      .filter((each) => each.type === type)
                      .map((each) => (
                        // What takes a field is offered where the entity has a field it can be of.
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
          </div>
          <p className="field-hint after-row">
            {kind.says} Its formula is <span className="mono">{formula}</span>.{' '}
            {kind.type === 'attribute'
              ? `Said of all ${allLabelOf(entity)} it is of every one, and said of a population of them it is of its members.`
              : ranks.has(kind.id)
                ? `Each is ranked among those that are asked: all ${allLabelOf(entity)}, or the members of a population of them, after whatever filters them.`
                : `Every population of ${allLabelOf(entity)} is told apart by it too.`}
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
              placeholder="Why the field is added. It is kept in the history of the entity."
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
