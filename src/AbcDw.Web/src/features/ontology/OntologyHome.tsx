import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router'
import { getOverview, ontologyKeys, type OntologyOverview } from '../../api/ontology'
import { PlannedParts } from '../../shell/PlannedFeature'
import { newPathOf } from './paths'

/** So many of something, in words: `1 rule`, `3 rules`. */
const counted = (count: number, one: string, several: string) => `${count.toLocaleString()} ${count === 1 ? one : several}`

/** What the ontology holds, in a sentence. */
function holds(overview: OntologyOverview): string {
  if (overview.populations + overview.relations + overview.rules === 0) {
    return 'Nothing is registered yet.'
  }

  return (
    `It holds ${counted(overview.populations, 'population', 'populations')}, ` +
    `${counted(overview.relations, 'relation', 'relations')}, and ${counted(overview.rules, 'rule', 'rules')}, ` +
    `with ${counted(overview.domains, 'knowledge domain', 'knowledge domains')} to file them under.`
  )
}

/**
 * What is shown beside the lists while nothing is open: what the ontology holds, what its
 * three kinds of object are, and what is not built yet.
 */
export function OntologyHome() {
  const overview = useQuery({ queryKey: ontologyKeys.overview, queryFn: getOverview })

  return (
    <div className="explainer">
      <h2>The ontology</h2>
      <p>
        The ontology says in words what the business talks about, so that the people who build the warehouse and the
        people who read it mean the same by the same word. {overview.data && holds(overview.data)}
      </p>
      {overview.data && overview.data.populations === 0 && (
        <p>
          <Link className="button primary" to={newPathOf('Population')}>
            Define the first population
          </Link>
        </p>
      )}
      <p>
        A <strong>population</strong> is a collection of things, such as parties, customers, or sales orders. It can
        be a subset of others: every customer is a party. Its membership says whether its parents and rules settle
        who its members are, or only narrow it down.
      </p>
      <p>
        A <strong>relation</strong> says how the members of one population relate to the members of another, such as a
        customer placing a sales order. Its ID says what it runs between:{' '}
        <span className="mono">customer--places--sales-order</span>.
      </p>
      <p>
        A <strong>rule</strong> is a statement that holds for the members of a population or for what a relation
        relates, such as that every sales order is placed by a customer. A rule is words: nothing runs it, and
        nothing is worked out from it.
      </p>
      <p>
        A <strong>knowledge domain</strong> is a subject to file objects under, such as Sales, and a tag is a plain
        word on an object. Everything that is registered, changed, or removed is kept in the history of its object,
        with who did it and why.
      </p>

      <h2>Not built yet</h2>
      <p>For now the ontology is words alone. Nothing ties it to the data of the warehouse yet.</p>
      <PlannedParts
        parts={[
          {
            title: 'Mappings',
            description:
              'Where each definition is found in the warehouse: the transformation and the key columns of a population or a relation.',
          },
          {
            title: 'Rules against data',
            description: 'The validation that lists what breaks a rule, and how each rule stands.',
          },
          {
            title: 'Import and export',
            description: 'The definitions as documents, to hand out of AbcDw and to take in again.',
          },
        ]}
      />
    </div>
  )
}
