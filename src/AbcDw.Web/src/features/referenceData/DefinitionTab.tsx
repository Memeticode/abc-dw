import type { Reference } from '../../api/references'
import { ReferenceColumns } from './ReferenceColumns'
import { ReferenceConstraints } from './ReferenceConstraints'
import { ReferenceIndexes } from './ReferenceIndexes'

/**
 * What a reference is made of: its columns, the constraints on its rows, and the indexes of
 * its table, in the order the definition of a table that a data source reads has them. Each
 * is a part of its own under a heading that folds it away, and each is changed where it is
 * shown: something new is added from the button beside its heading.
 */
export function DefinitionTab({ reference }: { reference: Reference }) {
  return (
    <div className="tab-content scroll">
      <ReferenceColumns reference={reference} />
      <ReferenceConstraints reference={reference} />
      <ReferenceIndexes reference={reference} />
    </div>
  )
}
