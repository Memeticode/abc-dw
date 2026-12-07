import { useQuery } from '@tanstack/react-query'
import { Outlet } from 'react-router'
import { isNotSetUp } from '../../api/client'
import { listReferences, queryKeys } from '../../api/references'
import { DatabaseNotSetUp } from '../../shell/DatabaseNotSetUp'
import { FeatureHeader } from '../../shell/FeatureHeader'
import { ReferenceList } from './ReferenceList'

/**
 * The Reference Data feature: the list of references, and beside it the one that is open.
 * Until the database has the schema that holds the references, the page says so in their place.
 */
export function ReferenceDataPage() {
  // The list pane reads the same answer. Here it only tells whether there is a list to show.
  const references = useQuery({ queryKey: queryKeys.references, queryFn: listReferences })

  return (
    <div className="feature">
      <FeatureHeader
        title="Reference Data"
        summary="The tables of fixed values that the warehouse's data refers to, each with a history of its changes."
      />
      {isNotSetUp(references.error) ? (
        <DatabaseNotSetUp error={references.error} />
      ) : (
        <div className="split">
          <ReferenceList />
          <section className="split-main">
            <Outlet />
          </section>
        </div>
      )}
    </div>
  )
}
