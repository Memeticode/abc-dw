import { EmptyState } from '../../components/Feedback'
import { useAllowed } from '../../shell/session'
import { ConnectionKindsCard } from './ConnectionKindsCard'
import { ConnectionsCard } from './ConnectionsCard'
import { DirectoriesCard } from './DirectoriesCard'

/**
 * Where connections are managed, which the heading at the top of the list opens: what the
 * database can connect to, with what a kind of connection needs installed from here, and under
 * that the connections there are, each of which is made, changed, and deleted here and nowhere
 * else. It says which login a connection signs in with, so it is shown to those who are shown
 * how the deployment is set up: an administrator changes what is here, an engineer reads it,
 * and it is not for a consumer, who sees the connections in the tree with nothing of how they
 * sign in.
 */
export function ConnectionsView() {
  const allowed = useAllowed()

  return allowed.seeAdministration ? (
    <section className="detail" aria-labelledby="connections">
      <header className="detail-header">
        <div>
          <h2 id="connections">Connections</h2>
          <p className="muted detail-intro">
            A connection says how to get into a server that holds data: where it is and which login to use. It is
            made, changed, and deleted here and nowhere else, by an administrator. In the list on the left each
            connection heads its sources, and sources are registered on it there. What the database can connect to
            depends on its engine, on what is installed in it, and on what its login may do, and what a kind of
            connection needs is installed here too. A connection can also go to a directory of files, which the
            host reads itself: those are under Directories, below.
          </p>
        </div>
      </header>
      <div className="detail-body">
        <ConnectionKindsCard />
        <ConnectionsCard />
        <DirectoriesCard />
      </div>
    </section>
  ) : (
    <EmptyState title="Managing connections is not for your role">
      How a connection signs in is read by engineers and changed by administrators. The connections there are, and
      the sources on each, are in the list on the left.
    </EmptyState>
  )
}
