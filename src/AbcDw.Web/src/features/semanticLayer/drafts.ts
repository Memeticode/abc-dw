import type {
  DatasetName,
  Entity,
  EntityMapping,
  Population,
  PopulationMapping,
  UniversalPopulation,
  ValueKind,
} from '../../api/semantic'
import { entityFieldsOf, orderToSave, saidFieldsOf } from './fieldOrder'
import { formsKey, formsOf } from './words'

// What the forms that define an entity and a population hold while they are being filled in,
// and how that is made from a definition and its mapping and into the two. A form holds both:
// what each field is, and the column of the dataset it is read from. Every field of a form
// holds text: what is left empty is left out.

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
  /** What it leads to: for a relation field the ID of an entity, and for a population field that of a population. */
  target: string
  /** For a population field, the relation field of the members that leads back. */
  relation: string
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

/** A field of a population that holds a value. */
export interface AttributeDraft extends FieldDraft {
  kind: ValueKind
  /** The forms the values are held in, as `formsKey` writes them. */
  forms: string
  /** The formula that works it out, or empty when it is read from a column. */
  expression: string
  /** The column of the dataset it is read from, or empty when it is not read from one. */
  column: string
}

/** A field of a population that leads to things of an entity. */
export interface RelationDraft extends FieldDraft {
  target: string
  /** The forms the things are held in. */
  forms: string
}

/** A field the members of a population are told apart by. */
export interface SegmentDraft extends FieldDraft {
  /** A kind of value, or `anEntity`. */
  holds: ValueKind | typeof anEntity
  /** The entity, when it holds a thing of one. */
  target: string
  expression: string
  /** The values there are, one on each line. */
  values: string
  /** The column of the dataset that says which members a row is about, or empty when the dataset is not cut by it. */
  column: string
  /** What that column holds in a row that is about all members. Empty for an empty column. */
  all: string
}

/** Where a field that a population has from its entity is read from the population's dataset. */
export interface InheritedColumn {
  column: string
  /** For a segment, what the column holds in a row that is about all members. */
  all: string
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

export interface PopulationDraft {
  id: string
  name: string
  description: string
  comprisedOf: string
  condition: string
  segments: SegmentDraft[]
  attributes: AttributeDraft[]
  relations: RelationDraft[]
  /** The dataset that holds what it says worked out, as `datasetText` writes it, or empty when it is read from none. */
  dataset: string
  /** Where the fields it has from its entity are read from that dataset, by their IDs. */
  inherited: Record<string, InheritedColumn>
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
})
export const blankSaid = (): SaidDraft => ({ ...blank(), type: 'attribute', holds: 'integer', forms: '', target: '', expression: '', values: '' })
export const blankAttribute = (): AttributeDraft => ({ ...blank(), kind: 'text', forms: '', expression: '', column: '' })
export const blankRelation = (): RelationDraft => ({ ...blank(), target: '', forms: '' })
export const blankSegment = (): SegmentDraft => ({ ...blank(), holds: 'text', target: '', expression: '', values: '', column: '', all: '' })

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
          : { target: field.target, relation: field.relation }),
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
    populationFields: populations.map((field) => ({ ...saidOf(field), target: field.target, relation: field.relation })),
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

/**
 * The form for a population: filled in from the one to change and from where what it says is
 * read, or empty for a new one, which is then of the entity it was started from when there is one.
 */
export function draftOfPopulation(population?: Population, comprisedOf = '', mapping?: PopulationMapping): PopulationDraft {
  if (population === undefined) {
    return {
      id: '',
      name: '',
      description: '',
      comprisedOf,
      condition: '',
      segments: [],
      attributes: [],
      relations: [],
      dataset: '',
      inherited: {},
    }
  }

  const segmentOf = new Map((mapping?.segments ?? []).map((each) => [each.field, each]))
  const columnOf = new Map((mapping?.attributes ?? []).map((each) => [each.field, each.column.name]))
  const own = new Set([...population.segmentFields, ...population.attributeFields].map((field) => field.id))
  return {
    ...named(population),
    comprisedOf: population.comprisedOf,
    condition: population.condition ?? '',
    segments: population.segmentFields.map((field) => ({
      ...named(field),
      holds: field.kind ?? anEntity,
      target: field.target ?? '',
      expression: field.expression ?? '',
      values: field.values.join('\n'),
      column: segmentOf.get(field.id)?.column.name ?? '',
      all: segmentOf.get(field.id)?.all ?? '',
    })),
    attributes: population.attributeFields.map((field) => ({
      ...named(field),
      kind: field.kind,
      forms: formsKey(field.forms),
      expression: field.expression ?? '',
      column: columnOf.get(field.id) ?? '',
    })),
    relations: population.relationFields.map((field) => ({ ...named(field), target: field.target, forms: formsKey(field.forms) })),
    dataset: mapping ? written(mapping.dataset) : '',
    // What the mapping reads that is no field of the population's own is one it has from its entity.
    inherited: Object.fromEntries([
      ...(mapping?.segments ?? []).filter((each) => !own.has(each.field)).map((each) => [each.field, { column: each.column.name, all: each.all ?? '' }]),
      ...(mapping?.attributes ?? []).filter((each) => !own.has(each.field)).map((each) => [each.field, { column: each.column.name, all: '' }]),
    ]),
  }
}

/**
 * Where what a population says is read from, as a form says it: the dataset, the column of
 * each segment it is cut by with what marks a row about all members, and the column of each
 * attribute that is read and not worked out. The fields the population has from its entity
 * come first, as they do wherever its fields are listed. Null when the form names no dataset.
 *
 * @param dataset The dataset the form names, or nothing when it names none.
 * @param inherited The IDs of the segments and of the attributes the population has from its entity.
 */
export function populationMappingOf(
  draft: PopulationDraft,
  dataset: DatasetName | undefined,
  inherited: { segments: string[]; attributes: string[] },
): PopulationMapping | null {
  if (dataset === undefined) return null
  const marked = (all: string) => (all.trim() === '' ? undefined : all.trim())
  const had = (ids: string[]) => ids.filter((id) => (draft.inherited[id]?.column ?? '') !== '')
  return {
    population: draft.id.trim(),
    dataset,
    segments: [
      ...had(inherited.segments).map((id) => ({
        field: id,
        column: { name: draft.inherited[id].column },
        all: marked(draft.inherited[id].all),
      })),
      ...draft.segments
        .filter((field) => field.column !== '')
        .map((field) => ({ field: field.id.trim(), column: { name: field.column }, all: marked(field.all) })),
    ],
    attributes: [
      ...had(inherited.attributes).map((id) => ({ field: id, column: { name: draft.inherited[id].column } })),
      ...draft.attributes
        // A field has one source: one that is worked out is not read from a dataset too, and neither is a list or a map yet.
        .filter((field) => field.column !== '' && field.expression.trim() === '' && field.forms === '')
        .map((field) => ({ field: field.id.trim(), column: { name: field.column } })),
    ],
  }
}

/** The population a form says. */
export function populationOf(draft: PopulationDraft): Population {
  return {
    ...saidOf(draft),
    comprisedOf: draft.comprisedOf,
    condition: said(draft.condition),
    segmentFields: draft.segments.map(segmentOf),
    attributeFields: draft.attributes.map((field) => ({
      ...saidOf(field),
      kind: field.kind,
      forms: formsOf(field.forms),
      expression: said(field.expression),
    })),
    relationFields: draft.relations.map((field) => ({ ...saidOf(field), target: field.target, forms: formsOf(field.forms) })),
  }
}
