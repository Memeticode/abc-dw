import { Link } from 'react-router'
import type { OntologyRelated } from '../../api/ontology'
import { objectPathOf } from './paths'

/**
 * An object that another names, as a link to its page: its ID, and beside it what it is
 * called when that is more than its ID. One that was removed says so and still leads to its
 * page, where its history is. An ID that no object ever had is no link.
 */
export function ObjectLink({ of }: { of: OntologyRelated }) {
  if (of.kind === null) {
    return <span className="mono">{of.id}</span>
  }

  return (
    <span className="object-link">
      <Link className="mono" to={objectPathOf(of.id)}>
        {of.id}
      </Link>
      {of.name !== of.id && <span className="muted">{of.name}</span>}
      {of.isRemoved && <span className="badge event-deleted">Removed</span>}
    </span>
  )
}

interface ObjectLinksProps {
  /** The IDs of the objects, in the order to list them in. */
  ids: readonly string[]
  /** What is known of an object by its ID. */
  named: (id: string) => OntologyRelated
  /** True to say under each rule what it states. */
  withStatements?: boolean
}

/** Some objects that another names, one under another, each a link to its page. */
export function ObjectLinks({ ids, named, withStatements = false }: ObjectLinksProps) {
  return (
    <ul className="object-links">
      {ids.map((id) => {
        const each = named(id)
        return (
          <li key={id}>
            <ObjectLink of={each} />
            {withStatements && each.statement !== null && <p className="statement">{each.statement}</p>}
          </li>
        )
      })}
    </ul>
  )
}
