import type { DatasetName, Population, PopulationMapping, ValueKind } from '../../api/semantic'
import { entityFieldsOf, orderToSave, saidFieldsOf } from './fieldOrder'
import { formsKey, formsOf } from './words'

// What the form that defines a population holds while it is being filled in, and how that is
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
  /**
   * For an attribute field, the formula that works it out, or empty when it is read from a
   * column. For a population field that a formula works out, the formula that gives the
   * entities it leads to.
   */
  expression: string
  /** For an attribute or a relation field, whether it is part of the key. */
  isKey: boolean
  /**
   * For an attribute or a relation field, the column of the dataset it is read from, or empty
   * when it is not read from one. That of a relation field holds the key of what it leads to.
   */
  column: string
  /**
   * The population it leads to: for a relation field, which leads to one entity of it, by its
   * singular ID, and for a population field, which leads to many, by its plural ID.
   */
  target: string
  /** For a population field, the relation field of the entities it leads to that leads back. */
  relation: string
  /** For a population field, whether a formula works it out, in place of a relation field that leads back. */
  byFormula: boolean
}

/** What stands in a segment's choice of kind for an entity of a population. */
export const anEntity = 'entity'

/** The types of field a population says of all its entities together. */
export type SaidFieldType = 'segment' | 'subset' | 'attribute'

/**
 * A field a population says of all its entities, in its form: something they are told apart
 * by, some of them, or a value worked out over them. It holds what any type says, of which
 * its type reads its own part, so that a field keeps what was filled in while its type is chosen.
 */
export interface SaidDraft extends FieldDraft {
  type: SaidFieldType
  /** For a segment or an attribute, a kind of value, or for a segment `anEntity`. */
  holds: ValueKind | typeof anEntity
  /** For an attribute, the forms the values are held in. */
  forms: string
  /** For a segment that tells apart by entities, the singular ID of their population. */
  target: string
  /** What each one has for a segment, which of them a subset holds, or how an attribute is worked out over them. */
  expression: string
  /** For a segment of values, the values there are, one on each line. */
  values: string
}

export interface PopulationDraft {
  /** The ID of one of them. */
  singularId: string
  /** The ID of all of them, which the population is addressed by. */
  pluralId: string
  /** What one of them is called. */
  singularName: string
  /** What all of them are called together. */
  pluralName: string
  description: string
  /** The ID of the attribute field that stands for one of them where it is shown, or empty when none does. */
  representation: string
  /** The dataset that holds one row for each, as `datasetText` writes it, or empty when it is read from none. */
  dataset: string
  /** The fields of each entity, in the order they are shown in. */
  fields: EntityFieldDraft[]
  /** What it says of all its entities together, in the order it is shown in. */
  said: SaidDraft[]
  /** The key fields the population had, in their order, which those that stay keep. */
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
  byFormula: false,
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
 * The form for a population: filled in from the one to change and from where it is read, or
 * with one empty attribute field for a new one.
 */
export function draftOfPopulation(population?: Population, mapping?: PopulationMapping): PopulationDraft {
  if (population === undefined) {
    return {
      singularId: '',
      pluralId: '',
      singularName: '',
      pluralName: '',
      description: '',
      representation: '',
      dataset: '',
      fields: [{ ...blankEntityField(), isKey: true }],
      said: [],
      keyOrder: [],
    }
  }

  const keys = new Set(population.keyFields)
  const columnOf = new Map((mapping?.core.fields ?? []).map((each) => [each.field, each.column.name]))
  return {
    singularId: population.singularId,
    pluralId: population.pluralId,
    singularName: population.singularName ?? '',
    pluralName: population.pluralName ?? '',
    description: population.description ?? '',
    representation: population.representationField ?? '',
    dataset: mapping ? written(mapping.core.dataset) : '',
    fields: entityFieldsOf(population).map((field) => ({
      ...blankEntityField(),
      ...named(field),
      type: field.type,
      isKey: keys.has(field.id),
      column: columnOf.get(field.id) ?? '',
      ...(field.type === 'attribute'
        ? { kind: field.kind, forms: formsKey(field.forms), expression: field.expression ?? '' }
        : field.type === 'relation'
          ? { target: field.target }
          : {
              target: field.target,
              relation: field.relation ?? '',
              byFormula: field.expression !== undefined,
              expression: field.expression ?? '',
            }),
    })),
    said: saidFieldsOf(population).map((field) => ({
      ...blankSaid(),
      ...named(field),
      type: field.type,
      expression: field.expression ?? '',
      ...(field.type === 'segment'
        ? { holds: field.kind ?? anEntity, target: field.target ?? '', values: field.values.join('\n') }
        : field.type === 'attribute'
          ? { holds: field.kind, forms: formsKey(field.forms) }
          : {}),
    })),
    keyOrder: population.keyFields,
  }
}

/** A segment as a form says it: told apart by entities of a population, or by a kind of value with the values there are. */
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
 * The population a form says, whole: what is not in the form, the population has no longer.
 * Its fields are kept in a list for each type, with the order of the form across them said
 * beside them when it is not one type after the other. The key fields it had keep their
 * order, and those ticked since come after them.
 */
export function populationOf(draft: PopulationDraft): Population {
  const of = <T extends { type: string }>(fields: T[], type: T['type']) => fields.filter((field) => field.type === type)
  const attributes = of(draft.fields, 'attribute')
  const relations = of(draft.fields, 'relation')
  const populations = of(draft.fields, 'population')
  const segments = of(draft.said, 'segment')
  const subsets = of(draft.said, 'subset')
  const values = of(draft.said, 'attribute')
  const ids = (fields: { id: string }[]) => fields.map((field) => field.id.trim())

  const ticked = ids(draft.fields.filter((field) => field.type !== 'population' && field.isKey))
  const placeOf = (id: string) => {
    const place = draft.keyOrder.indexOf(id)
    return place < 0 ? draft.keyOrder.length : place
  }
  return {
    singularId: draft.singularId.trim(),
    pluralId: draft.pluralId.trim(),
    singularName: said(draft.singularName),
    pluralName: said(draft.pluralName),
    description: said(draft.description),
    // A sort keeps the order of those that compare the same, so the new ones stay in the order of the form.
    keyFields: [...ticked].sort((a, b) => placeOf(a) - placeOf(b)),
    representationField: said(draft.representation),
    entityAttributeFields: attributes.map((field) => ({
      ...saidOf(field),
      kind: field.kind,
      forms: formsOf(field.forms),
      expression: said(field.expression),
    })),
    entityRelationFields: relations.map((field) => ({ ...saidOf(field), target: field.target })),
    // A field that leads to many has one source: the formula that works it out, or the relation field that leads back.
    entityPopulationFields: populations.map((field) =>
      field.byFormula
        ? { ...saidOf(field), target: field.target, expression: said(field.expression) }
        : { ...saidOf(field), target: field.target, relation: field.relation },
    ),
    entityFieldOrder: orderToSave(ids(draft.fields), ids([...attributes, ...relations, ...populations])),
    populationSegmentFields: segments.map(segmentOf),
    // A subset holds entities of the population that says it, which it names by its plural ID. The list is left out
    // where there is none, so that a population without subsets is written as it always was.
    ...(subsets.length > 0
      ? { populationSubsetFields: subsets.map((field) => ({ ...saidOf(field), target: draft.pluralId.trim(), expression: field.expression.trim() })) }
      : {}),
    populationAttributeFields: values.map((field) => ({
      ...saidOf(field),
      // An attribute holds a kind of value: the choice of an entity is a segment's alone.
      kind: field.holds === anEntity ? 'text' : field.holds,
      forms: formsOf(field.forms),
      expression: said(field.expression),
    })),
    populationFieldOrder: orderToSave(ids(draft.said), ids([...segments, ...subsets, ...values])),
  }
}

/**
 * Where a population is read from, as a form says it: the dataset, and the column of each field
 * that has one and holds one value, in the order of the form. Null when the form names no dataset.
 *
 * @param dataset The dataset the form names, or nothing when it names none.
 */
export function populationMappingOf(draft: PopulationDraft, dataset: DatasetName | undefined): PopulationMapping | null {
  if (dataset === undefined) return null
  // A field has one source: one that a formula works out is not read from a column too.
  const read = draft.fields.filter(
    (field) =>
      field.column !== '' &&
      (field.type === 'relation' || (field.type === 'attribute' && field.forms === '' && field.expression.trim() === '')),
  )
  return {
    population: draft.pluralId.trim(),
    core: { dataset, fields: read.map((field) => ({ field: field.id.trim(), column: { name: field.column } })) },
  }
}
