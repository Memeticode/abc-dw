import type { Reference } from '../../api/references'
import { Section } from '../../components/Section'
import { ReferenceColumns } from './ReferenceColumns'
import { ReferenceConstraints } from './ReferenceConstraints'
import { ReferenceIndexes } from './ReferenceIndexes'

/**
 * What a reference is made of: its columns, the constraints on its rows, and the indexes of
 * its table, in the order the definition of a table that a data source reads has them. Each
 * is a part of its own that can be folded away, and each is changed where it is shown.
 */
export function DefinitionTab({ reference }: { reference: Reference }) {
  return (
    <div className="tab-content scroll">
      <Section title="Columns">
        <ReferenceColumns reference={reference} />
      </Section>
      <Section title="Constraints">
        <ReferenceConstraints reference={reference} />
      </Section>
      <Section title="Indexes">
        <ReferenceIndexes reference={reference} />
      </Section>
    </div>
  )
}
