import { useQueryClient } from '@tanstack/react-query'
import { previewSetDescription, queryKeys, setDescription, type Reference } from '../../api/references'
import { DescriptionPanel } from '../../components/DescriptionPanel'
import { ReferenceColumns } from './ReferenceColumns'
import { ReferenceConstraints } from './ReferenceConstraints'
import { ReferenceIndexes } from './ReferenceIndexes'

/**
 * What a reference is made of: first what it holds and what it is for, then its columns, the
 * constraints on its rows, and the indexes of its table, in the order the definition of a
 * table that a data source reads has them. Each is a part of its own under a heading that
 * folds it away, and each is changed where it is shown: something new is added from the
 * button beside its heading.
 */
export function DefinitionTab({ reference }: { reference: Reference }) {
  const queryClient = useQueryClient()
  return (
    <div className="tab-content scroll">
      <DescriptionPanel
        subject={reference.id}
        noun="reference"
        description={reference.description}
        placeholder="What the reference holds and what it is for."
        keptIn="It is kept in the database as the comment of the reference's table."
        whyIsKeptIn="the history of the definition"
        confirmNote={<p>It is kept as the comment of the reference's table, where other tools can read it too.</p>}
        preview={(description) => previewSetDescription(reference.id, description)}
        apply={(description, why) => setDescription(reference.id, description, why)}
        onDone={() => {
          void queryClient.invalidateQueries({ queryKey: queryKeys.reference(reference.id) })
          // The list finds references by their descriptions too.
          void queryClient.invalidateQueries({ queryKey: queryKeys.references, exact: true })
        }}
      />
      <ReferenceColumns reference={reference} />
      <ReferenceConstraints reference={reference} />
      <ReferenceIndexes reference={reference} />
    </div>
  )
}
