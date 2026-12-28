import type { Entity, Population, UniversalPopulation, ValueKind } from '../../api/semantic'
import { formsKey, formsOf } from './words'

// What the forms that define an entity and a population hold while they are being filled in,
// and how that is made from a definition and into one. Every field of a form holds text: what
// is left empty is left out of the definition.

/** What every field of a definition has in a form. */
interface FieldDraft {
  /** What tells the rows of a form apart while they are added and removed. It is not part of the definition. */
  draftId: number
  id: string
  name: string
  description: string
}

/** A field that holds a value, of an entity or of a population. */
export interface AttributeDraft extends FieldDraft {
  kind: ValueKind
  /** The forms the values are held in, as `formsKey` writes them. */
  forms: string
  /** For a field of an entity, whether it is part of the key. */
  isKey: boolean
  /** For a field of a population, how it is worked out. */
  expression: string
}

/** A field that leads to an entity, from an entity or from a population. */
export interface RelationDraft extends FieldDraft {
  target: string
  /** For a field of a population, the forms the things are held in. */
  forms: string
  /** For a field of an entity, whether it is part of the key. */
  isKey: boolean
}

/** A field of an entity that leads to a population. */
export interface PopulationFieldDraft extends FieldDraft {
  target: string
  relation: string
}

/** What stands in a segment's choice of kind for a thing of an entity. */
export const anEntity = 'entity'

/** A field the members of a population are told apart by. */
export interface SegmentDraft extends FieldDraft {
  /** A kind of value, or `anEntity`. */
  holds: ValueKind | typeof anEntity
  /** The entity, when it holds a thing of one. */
  target: string
  expression: string
  /** The values there are, one on each line. */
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
   * What else the entity says of all its things together, which this form does not show. It
   * is sent back as it came, so that giving them a name takes none of it away.
   */
  universal: UniversalPopulation | undefined
  attributes: AttributeDraft[]
  relations: RelationDraft[]
  populations: PopulationFieldDraft[]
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
}

let lastDraftId = 0
const nextDraftId = () => ++lastDraftId

const blank = () => ({ draftId: nextDraftId(), id: '', name: '', description: '' })

export const blankAttribute = (): AttributeDraft => ({ ...blank(), kind: 'text', forms: '', isKey: false, expression: '' })
export const blankRelation = (): RelationDraft => ({ ...blank(), target: '', forms: '', isKey: false })
export const blankPopulationField = (): PopulationFieldDraft => ({ ...blank(), target: '', relation: '' })
export const blankSegment = (): SegmentDraft => ({ ...blank(), holds: 'text', target: '', expression: '', values: '' })

const named = (field: { id: string; name?: string; description?: string }) => ({
  draftId: nextDraftId(),
  id: field.id,
  name: field.name ?? '',
  description: field.description ?? '',
})

/** What was typed, or nothing when nothing was. */
const said = (text: string) => (text.trim() === '' ? undefined : text.trim())

const saidOf = (draft: { id: string; name: string; description: string }) => ({ id: draft.id.trim(), name: said(draft.name), description: said(draft.description) })

/** The form for an entity: filled in from the one to change, or with one empty attribute field for a new one. */
export function draftOfEntity(entity?: Entity): EntityDraft {
  if (entity === undefined) {
    return {
      id: '',
      name: '',
      allName: '',
      description: '',
      universal: undefined,
      attributes: [{ ...blankAttribute(), isKey: true }],
      relations: [],
      populations: [],
      keyOrder: [],
    }
  }

  const keys = new Set(entity.keyFields)
  return {
    ...named(entity),
    allName: entity.universalPopulation?.name ?? '',
    universal: entity.universalPopulation,
    attributes: entity.attributeFields.map((field) => ({
      ...named(field),
      kind: field.kind,
      forms: formsKey(field.forms),
      isKey: keys.has(field.id),
      expression: '',
    })),
    relations: entity.relationFields.map((field) => ({
      ...named(field),
      target: field.target,
      forms: '',
      isKey: keys.has(field.id),
    })),
    populations: entity.populationFields.map((field) => ({ ...named(field), target: field.target, relation: field.relation })),
    keyOrder: entity.keyFields,
  }
}

/**
 * The entity a form says. The key fields it had keep their order, and those ticked since come
 * after them. What it says of all its things together is stated only when there is something
 * to state: with nothing kept and no name given it is left out, which leaves it as it is.
 */
export function entityOf(draft: EntityDraft): Entity {
  const allName = said(draft.allName)
  const ticked = [...draft.attributes, ...draft.relations].filter((field) => field.isKey).map((field) => field.id.trim())
  const placeOf = (id: string) => {
    const place = draft.keyOrder.indexOf(id)
    return place < 0 ? draft.keyOrder.length : place
  }
  return {
    ...saidOf(draft),
    attributeFields: draft.attributes.map((field) => ({ ...saidOf(field), kind: field.kind, forms: formsOf(field.forms) })),
    relationFields: draft.relations.map((field) => ({ ...saidOf(field), target: field.target })),
    populationFields: draft.populations.map((field) => ({ ...saidOf(field), target: field.target, relation: field.relation })),
    // A sort keeps the order of those that compare the same, so the new ones stay in the order of the form.
    keyFields: [...ticked].sort((a, b) => placeOf(a) - placeOf(b)),
    universalPopulation:
      draft.universal === undefined && allName === undefined
        ? undefined
        : {
            ...draft.universal,
            name: allName,
            segmentFields: draft.universal?.segmentFields ?? [],
            attributeFields: draft.universal?.attributeFields ?? [],
          },
  }
}

/**
 * The form for a population: filled in from the one to change, or empty for a new one, which
 * is then of the entity it was started from when there is one.
 */
export function draftOfPopulation(population?: Population, comprisedOf = ''): PopulationDraft {
  if (population === undefined) {
    return { id: '', name: '', description: '', comprisedOf, condition: '', segments: [], attributes: [], relations: [] }
  }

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
    })),
    attributes: population.attributeFields.map((field) => ({
      ...named(field),
      kind: field.kind,
      forms: formsKey(field.forms),
      isKey: false,
      expression: field.expression ?? '',
    })),
    relations: population.relationFields.map((field) => ({
      ...named(field),
      target: field.target,
      forms: formsKey(field.forms),
      isKey: false,
    })),
  }
}

/** The population a form says. */
export function populationOf(draft: PopulationDraft): Population {
  return {
    ...saidOf(draft),
    comprisedOf: draft.comprisedOf,
    condition: said(draft.condition),
    segmentFields: draft.segments.map((field) =>
      field.holds === anEntity
        ? { ...saidOf(field), target: field.target, expression: said(field.expression), values: [] }
        : {
            ...saidOf(field),
            kind: field.holds,
            expression: said(field.expression),
            values: field.values
              .split('\n')
              .map((value) => value.trim())
              .filter((value) => value !== ''),
          },
    ),
    attributeFields: draft.attributes.map((field) => ({
      ...saidOf(field),
      kind: field.kind,
      forms: formsOf(field.forms),
      expression: said(field.expression),
    })),
    relationFields: draft.relations.map((field) => ({ ...saidOf(field), target: field.target, forms: formsOf(field.forms) })),
  }
}
