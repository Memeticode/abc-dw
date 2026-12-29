import type { DatasetName, Entity, EntityMapping, UniversalPopulation, ValueKind } from '../../api/semantic'
import { entityFieldsOf, orderToSave, saidFieldsOf } from './fieldOrder'
import { formsKey, formsOf } from './words'

// What the form that defines an entity holds while it is being filled in, and how that is
// made from a definition and its mapping and into the two. The form holds both: what each
// field is, and the column of the dataset it is read from. Every field of the form holds
// text: what is left empty is left out.

/** What every field of a definition has in a form. */
interface FieldDraft {
  /** What tells the rows of a form apart while they are added and removed. It is not part of the definition. */
  draftId: number
  id: string
  name: string
  description: string
}

/** The types of field an entity has. */
export type EntityFieldType = 'attribute' | 'relation' | 'population'

/**
 * A field of an entity in its form. It holds what any type of field says, of which its type
 * reads its own part, so that a field keeps what was filled in while its type is chosen.
 */
export interface EntityFieldDraft extends FieldDraft {
  type: EntityFieldType
  /** For an attribute field, the kind of value. */
  kind: ValueKind
  /** For an attribute field, the forms the values are held in, as `formsKey` writes them. */
  forms: string
  /** For an attribute field, the formula that works it out, or empty when it is read from a column. */
  expression: string
  /** For an attribute or a relation field, whether it is part of the key. */
  isKey: boolean
  /**
   * For an attribute or a relation field, the column of the dataset it is read from, or empty
   * when it is not read from one. That of a relation field holds the key of what it leads to.
   */
  column: string
  /** The ID of the entity it leads to: one thing of it for a relation field, and many for a population field. */
  target: string
  /** For a population field, the relation field of the things it leads to that leads back. */
  relation: string
  /** For a population field, which of them it leads to, as a formula, or empty for all of them. */
  filter: string
}

/** What stands in a segment's choice of kind for a thing of an entity. */
export const anEntity = 'entity'

/** The types of field an entity says of all its things together. */
export type SaidFieldType = 'segment' | 'attribute'

/** A field an entity says of all its things, in its form: something they are told apart by, or a value worked out over them. */
export interface SaidDraft extends FieldDraft {
  type: SaidFieldType
  /** A kind of value, or for a segment `anEntity`. */
  holds: ValueKind | typeof anEntity
  /** For an attribute, the forms the values are held in. */
  forms: string
  /** For a segment that tells apart by things, their entity. */
  target: string
  /** What each one has for a segment, or how an attribute is worked out over them. */
  expression: string
  /** For a segment of values, the values there are, one on each line. */
  values: string
}

export interface EntityDraft {
  id: string
  /** What one of its things is called. */
  name: string
  /** What all its things are called together: the name of its universal population. */
  allName: string
  description: string
  /**
   * What the entity says of all its things together as it came. What this form does not
   * show of it, its description, is sent back as it was.
   */
  universal: UniversalPopulation | undefined
  /** The ID of the attribute field that stands for one of them where it is shown, or empty when none does. */
  representation: string
  /** The dataset that holds one row for each, as `datasetText` writes it, or empty when it is read from none. */
  dataset: string
  /** Its fields, in the order they are shown in. */
  fields: EntityFieldDraft[]
  /** What it says of all its things together, in the order it is shown in. */
  said: SaidDraft[]
  /** The key fields the entity had, in their order, which those that stay keep. */
  keyOrder: string[]
}

let lastDraftId = 0
const nextDraftId = () => ++lastDraftId

const blank = () => ({ draftId: nextDraftId(), id: '', name: '', description: '' })

export const blankEntityField = (): EntityFieldDraft => ({
  ...blank(),
  type: 'attribute',
  kind: 'text',
  forms: '',
  expression: '',
  isKey: false,
  column: '',
  target: '',
  relation: '',
  filter: '',
})
export const blankSaid = (): SaidDraft => ({ ...blank(), type: 'attribute', holds: 'integer', forms: '', target: '', expression: '', values: '' })

const named = (field: { id: string; name?: string; description?: string }) => ({
  draftId: nextDraftId(),
  id: field.id,
  name: field.name ?? '',
  description: field.description ?? '',
})

/** What was typed, or nothing when nothing was. */
const said = (text: string) => (text.trim() === '' ? undefined : text.trim())

const saidOf = (draft: { id: string; name: string; description: string }) => ({ id: draft.id.trim(), name: said(draft.name), description: said(draft.description) })

/** A dataset as it is written: its schema and its name with a dot between them. */
const written = (dataset: DatasetName) => `${dataset.schema}.${dataset.name}`

/**
 * The form for an entity: filled in from the one to change and from where it is read, or
 * with one empty attribute field for a new one.
 */
export function draftOfEntity(entity?: Entity, mapping?: EntityMapping): EntityDraft {
  if (entity === undefined) {
    return {
      id: '',
      name: '',
      allName: '',
      description: '',
      universal: undefined,
      representation: '',
      dataset: '',
      fields: [{ ...blankEntityField(), isKey: true }],
      said: [],
      keyOrder: [],
    }
  }

  const keys = new Set(entity.keyFields)
  const columnOf = new Map((mapping?.core.fields ?? []).map((each) => [each.field, each.column.name]))
  return {
    ...named(entity),
    allName: entity.universalPopulation?.name ?? '',
    universal: entity.universalPopulation,
    representation: entity.representationField ?? '',
    dataset: mapping ? written(mapping.core.dataset) : '',
    fields: entityFieldsOf(entity).map((field) => ({
      ...blankEntityField(),
      ...named(field),
      type: field.type,
      isKey: keys.has(field.id),
      column: columnOf.get(field.id) ?? '',
      ...(field.type === 'attribute'
        ? { kind: field.kind, forms: formsKey(field.forms), expression: field.expression ?? '' }
        : field.type === 'relation'
          ? { target: field.target }
          : { target: field.target, relation: field.relation, filter: field.filter ?? '' }),
    })),
    said: saidFieldsOf(entity.universalPopulation).map((field) => ({
      ...named(field),
      type: field.type,
      expression: field.expression ?? '',
      ...(field.type === 'segment'
        ? { holds: field.kind ?? anEntity, forms: '', target: field.target ?? '', values: field.values.join('\n') }
        : { holds: field.kind, forms: formsKey(field.forms), target: '', values: '' }),
    })),
    keyOrder: entity.keyFields,
  }
}

/** A segment as a form says it: told apart by things of an entity, or by a kind of value with the values there are. */
function segmentOf(draft: { id: string; name: string; description: string; holds: ValueKind | typeof anEntity; target: string; expression: string; values: string }) {
  return draft.holds === anEntity
    ? { ...saidOf(draft), target: draft.target, expression: said(draft.expression), values: [] }
    : {
        ...saidOf(draft),
        kind: draft.holds,
        expression: said(draft.expression),
        values: draft.values
          .split('\n')
          .map((value) => value.trim())
          .filter((value) => value !== ''),
      }
}

/**
 * The entity a form says. Its fields are kept in a list for each type, with the order of the
 * form across them said beside them when it is not one type after the other. The key fields
 * it had keep their order, and those ticked since come after them. What it says of all its
 * things together is stated only when there is something to state: with nothing kept, no
 * name given, and no field it is left out, which leaves it as it is.
 */
export function entityOf(draft: EntityDraft): Entity {
  const allName = said(draft.allName)
  const of = <T extends { type: string }>(fields: T[], type: T['type']) => fields.filter((field) => field.type === type)
  const attributes = of(draft.fields, 'attribute')
  const relations = of(draft.fields, 'relation')
  const populations = of(draft.fields, 'population')
  const segments = of(draft.said, 'segment')
  const values = of(draft.said, 'attribute')
  const ids = (fields: { id: string }[]) => fields.map((field) => field.id.trim())

  const ticked = ids(draft.fields.filter((field) => field.type !== 'population' && field.isKey))
  const placeOf = (id: string) => {
    const place = draft.keyOrder.indexOf(id)
    return place < 0 ? draft.keyOrder.length : place
  }
  return {
    ...saidOf(draft),
    attributeFields: attributes.map((field) => ({
      ...saidOf(field),
      kind: field.kind,
      forms: formsOf(field.forms),
      expression: said(field.expression),
    })),
    relationFields: relations.map((field) => ({ ...saidOf(field), target: field.target })),
    populationFields: populations.map((field) => ({
      ...saidOf(field),
      target: field.target,
      relation: field.relation,
      filter: said(field.filter),
    })),
    // A sort keeps the order of those that compare the same, so the new ones stay in the order of the form.
    keyFields: [...ticked].sort((a, b) => placeOf(a) - placeOf(b)),
    representationField: said(draft.representation),
    fieldOrder: orderToSave(ids(draft.fields), ids([...attributes, ...relations, ...populations])),
    universalPopulation:
      draft.universal === undefined && allName === undefined && draft.said.length === 0
        ? undefined
        : {
            description: draft.universal?.description,
            name: allName,
            segmentFields: segments.map(segmentOf),
            attributeFields: values.map((field) => ({
              ...saidOf(field),
              // An attribute holds a kind of value: the choice of an entity is a segment's alone.
              kind: field.holds === anEntity ? 'text' : field.holds,
              forms: formsOf(field.forms),
              expression: said(field.expression),
            })),
            fieldOrder: orderToSave(ids(draft.said), ids([...segments, ...values])),
          },
  }
}

/**
 * Where an entity is read from, as a form says it: the dataset, and the column of each field
 * that has one and holds one value, in the order of the form. Null when the form names no dataset.
 *
 * @param dataset The dataset the form names, or nothing when it names none.
 */
export function entityMappingOf(draft: EntityDraft, dataset: DatasetName | undefined): EntityMapping | null {
  if (dataset === undefined) return null
  // A field has one source: one that a formula works out is not read from a column too.
  const read = draft.fields.filter(
    (field) =>
      field.column !== '' &&
      (field.type === 'relation' || (field.type === 'attribute' && field.forms === '' && field.expression.trim() === '')),
  )
  return {
    entity: draft.id.trim(),
    core: { dataset, fields: read.map((field) => ({ field: field.id.trim(), column: { name: field.column } })) },
  }
}
