import { Link } from 'react-router'
import type { ApiError } from '../api/client'
import { EmptyState } from '../components/Feedback'

/**
 * Fills the page of a feature that needs a schema or table of AbcDw's own that the database
 * does not have. The feature creates nothing on the way: it says what is missing, in the words
 * of the server, and points to Engine under Administration, where the database is set up.
 */
export function DatabaseNotSetUp({ error }: { error: ApiError }) {
  return (
    <EmptyState title="The database is not set up">
      <p>{error.message}</p>
      <Link className="button primary" to="/administration/engine">
        Go to Administration
      </Link>
    </EmptyState>
  )
}
