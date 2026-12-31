import type {
  EntityAttributeField,
  EntityPopulationField,
  EntityRelationField,
  Population,
  PopulationAttributeField,
  PopulationSegmentField,
  PopulationSubsetField,
} from '../../api/semantic'

// The order the fields of a population are shown in. A population keeps its entity fields in
// a list for each type, and says the order across them with the IDs in a row, so that a
// relation field can stand between two attribute fields. The same goes for what it says of
// all its entities: its segments, its subsets, and its attributes. Every place that lists
// fields reads them through here.

/** A field of an entity, with which type of field it is. */
export type EntityField =
  | ({ type: 'attribute' } & EntityAttributeField)
  | ({ type: 'relation' } & EntityRelationField)
  | ({ type: 'population' } & EntityPopulationField)

/** A field a population says of all its entities, with which type of field it is. */
export type SaidField =
  | ({ type: 'segment' } & PopulationSegmentField)
  | ({ type: 'subset' } & PopulationSubsetField)
  | ({ type: 'attribute' } & PopulationAttributeField)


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

/** The entity fields of a population in the order they are shown in. */
export function entityFieldsOf(population: Population): EntityField[] {
  return inOrder<EntityField>(
    [
      ...population.entityAttributeFields.map((field) => ({ type: 'attribute' as const, ...field })),
      ...population.entityRelationFields.map((field) => ({ type: 'relation' as const, ...field })),
      ...population.entityPopulationFields.map((field) => ({ type: 'population' as const, ...field })),
    ],
    population.entityFieldOrder,
  )
}

/** What a population says of all its entities, its population fields, in the order they are shown in. */
export function saidFieldsOf(population: Population): SaidField[] {
  return inOrder<SaidField>(
    [
      ...population.populationSegmentFields.map((field) => ({ type: 'segment' as const, ...field })),
      ...(population.populationSubsetFields ?? []).map((field) => ({ type: 'subset' as const, ...field })),
      ...population.populationAttributeFields.map((field) => ({ type: 'attribute' as const, ...field })),
    ],
    population.populationFieldOrder,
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
