import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Outlet } from 'react-router'
import { isNotSetUp } from '../../api/client'
import { getOverview, ontologyKeys } from '../../api/ontology'
import { Split } from '../../components/Split'
import { DatabaseNotSetUp } from '../../shell/DatabaseNotSetUp'
import { FeatureHeader } from '../../shell/FeatureHeader'
import type { OntologyOutlet } from './ontologyOutlet'
import { OntologyList } from './OntologyList'

/**
 * The Ontology feature: the populations, the relations, and the rules on the left, with the
 * way to the knowledge domains and to the graph, and on the right the one that is open, the
 * form that defines one, or one of those two views. Until the database has the tables that
 * hold the ontology, the page says so in their place.
 */
export function OntologyPage() {
  // Here it only tells whether there is an ontology to show. The view that opens first reads the same answer.
  const overview = useQuery({ queryKey: ontologyKeys.overview, queryFn: getOverview })
  // Which knowledge domain the lists are narrowed to. It is kept here, since the page of the domains sets it as well.
  const [domain, setDomain] = useState<string | null>(null)

  return (
    <div className="feature">
      <FeatureHeader
        title="Ontology"
        summary="The concepts of the business in words: the populations it talks about, the relations between them, and the rules that hold for them."
      />
      {isNotSetUp(overview.error) ? (
        <DatabaseNotSetUp error={overview.error} />
      ) : (
        <Split list={<OntologyList domain={domain} onDomain={setDomain} />}>
          <Outlet context={{ showDomain: setDomain } satisfies OntologyOutlet} />
        </Split>
      )}
    </div>
  )
}
