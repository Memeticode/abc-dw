import type {
  Entity,
  EntityAttributeField,
  EntityPopulationField,
  EntityRelationField,
  PopulationAttributeField,
  PopulationSegmentField,
  UniversalPopulation,
} from '../../api/semantic'

// The order the fields of an entity are shown in. An entity keeps its fields in a list for
// each type, and says the order across them with the IDs in a row, so that a relation field
// can stand between two attribute fields. The same goes for what it says of all its things:
// its segments and its attributes. Every place that lists fields reads them through here.

/** A field of an entity, with which type of field it is. */
export type EntityField =
  | ({ type: 'attribute' } & EntityAttributeField)
  | ({ type: 'relation' } & EntityRelationField)
  | ({ type: 'population' } & EntityPopulationField)

/** A field an entity says of all its things, with which type of field it is. */
export type SaidField = ({ type: 'segment' } & PopulationSegmentField) | ({ type: 'attribute' } & PopulationAttributeField)

/** Fields in the order that is named. One the order leaves out comes after those it lists, where it stood. */
export function inOrder<T extends { id: string }>(fields: T[], order: string[] | undefined): T[] {
  if (order === undefined) return fields
  const placeOf = (field: T) => {
    const place = order.indexOf(field.id)
    return place < 0 ? order.length : place
  }
  // A sort keeps the order of those that compare the same.
  return [...fields].sort((a, b) => placeOf(a) - placeOf(b))
}

/** The fields of an entity in the order they are shown in. */
export function entityFieldsOf(entity: Entity): EntityField[] {
  return inOrder<EntityField>(
    [
      ...entity.attributeFields.map((field) => ({ type: 'attribute' as const, ...field })),
      ...entity.relationFields.map((field) => ({ type: 'relation' as const, ...field })),
      ...entity.populationFields.map((field) => ({ type: 'population' as const, ...field })),
    ],
    entity.fieldOrder,
  )
}

/** What an entity says of all its things, in the order it is shown in. */
export function saidFieldsOf(said: UniversalPopulation | undefined): SaidField[] {
  return inOrder<SaidField>(
    [
      ...(said?.segmentFields ?? []).map((field) => ({ type: 'segment' as const, ...field })),
      ...(said?.attributeFields ?? []).map((field) => ({ type: 'attribute' as const, ...field })),
    ],
    said?.fieldOrder,
  )
}

/**
 * The order to save for fields as a form has them, or nothing when it is the order they have
 * anyway: each type after the other, as `byType` lists them. A definition whose fields were
 * never moved is then written as it always was.
 */
export function orderToSave(ids: string[], byType: string[]): string[] | undefined {
  return ids.every((id, index) => id === byType[index]) ? undefined : ids
}
