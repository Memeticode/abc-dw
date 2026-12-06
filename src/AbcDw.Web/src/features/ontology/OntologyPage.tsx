import { PlannedFeature } from '../../shell/PlannedFeature'

/** The Ontology feature: the business concepts of the warehouse, and the data that represents each. */
export function OntologyPage() {
  return (
    <PlannedFeature
      title="Ontology"
      summary="The business concepts of the warehouse, defined in words and mapped to the data that represents them."
      parts={[
        {
          title: 'Populations',
          description:
            'The things the business talks about, such as Sales Order, and the populations each one is a subset of.',
        },
        {
          title: 'Relations',
          description: 'How the members of one population relate to the members of another.',
        },
        {
          title: 'Rules',
          description: 'The statements that decide who is a member of a population, and that constrain a relation.',
        },
        {
          title: 'Mappings',
          description:
            'Where each definition is found in the warehouse: the transformation and key columns of a population or a relation, and the view that lists what breaks a rule.',
        },
      ]}
    />
  )
}
