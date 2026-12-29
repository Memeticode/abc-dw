import { useQuery } from '@tanstack/react-query'
import { Outlet } from 'react-router'
import { isNotSetUp } from '../../api/client'
import { getSemanticLayer, semanticKeys } from '../../api/semantic'
import { Split } from '../../components/Split'
import { DatabaseNotSetUp } from '../../shell/DatabaseNotSetUp'
import { FeatureHeader } from '../../shell/FeatureHeader'
import { SemanticList } from './SemanticList'

/**
 * The Semantic Layer feature: the populations on the left, and on the right the graph of them
 * all, or the one that is open. Until the database has the tables
 * that keep the semantic layer, the page says so in their place.
 */
export function SemanticLayerPage() {
  // The list and the graph read the same answer. Here it only tells whether there is anything to show.
  const layer = useQuery({ queryKey: semanticKeys.layer, queryFn: getSemanticLayer })

  return (
    <div className="feature">
      <FeatureHeader
        title="Semantic Layer"
        summary="What the data is about, in the words of the business: the populations, what is known of each of their entities, and what is said of all of them together."
      />
      {isNotSetUp(layer.error) ? (
        <DatabaseNotSetUp error={layer.error} />
      ) : (
        <Split list={<SemanticList />}>
          <Outlet />
        </Split>
      )}
    </div>
  )
}
