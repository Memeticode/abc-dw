import {
  allLabelOf,
  type Entity,
  type Population,
  type PopulationAttributeField,
  type PopulationSegmentField,
  type SemanticLayer,
} from '../../api/semantic'
import { inOrder } from './fieldOrder'

// What a population has beside what it declares: the segments and attributes its entity says
// of all its things, which every population of the entity has too. They are the entity's and
// are changed there, and are worked out over the members of whichever population is asked.

/** A field a population has, with whether it has it from its entity. */
export interface Had<TField> {
  field: TField
  isInherited: boolean
}

/**
 * Every segment and attribute a population has: the ones it inherits first, in the order its
 * entity names for them, then its own, in the order they were declared.
 */
export function fieldsOf(population: Population, layer: SemanticLayer) {
  const entity = layer.entities.find((each) => each.id === population.comprisedOf)
  const said = entity?.universalPopulation
  const had = <TField extends { id: string }>(inherited: TField[] | undefined, own: TField[]): Had<TField>[] => [
    ...inOrder(inherited ?? [], said?.fieldOrder).map((field) => ({ field, isInherited: true })),
    ...own.map((field) => ({ field, isInherited: false })),
  ]
  return {
    /** The entity whose things the members are, when there is one with that ID. */
    entity,
    segments: had<PopulationSegmentField>(said?.segmentFields, population.segmentFields),
    attributes: had<PopulationAttributeField>(said?.attributeFields, population.attributeFields),
  }
}

/**
 * What heads the part of an entity that is about all its things: `All Sales Orders`, the name
 * alone when it says all already, as `All Calls` does, and `All of them` while they have no
 * name together.
 */
export function allOfThem(entity: Entity): string {
  const name = entity.universalPopulation?.name
  if (name === undefined) return 'All of them'
  return /^all\s/i.test(name) ? name : `All ${allLabelOf(entity)}`
}
