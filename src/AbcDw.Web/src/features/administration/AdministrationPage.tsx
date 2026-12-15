import { useQuery } from '@tanstack/react-query'
import { administrationKeys, getDatabase } from '../../api/administration'
import { ErrorNote, Loading } from '../../components/Feedback'
import { FeatureHeader } from '../../shell/FeatureHeader'
import { PlannedParts } from '../../shell/PlannedFeature'
import { ConnectionKindsCard } from './ConnectionKindsCard'
import { ConnectionsCard } from './ConnectionsCard'
import { DatabaseCard } from './DatabaseCard'
import { EnvironmentCard } from './EnvironmentCard'
import { SecretsCard } from './SecretsCard'

/**
 * The Administration feature: what the deployment calls itself, how it is set up, and who has
 * access to it. Each part of it that is built can be folded away by its heading, and is open
 * to begin with.
 */
export function AdministrationPage() {
  const database = useQuery({ queryKey: administrationKeys.database, queryFn: getDatabase })

  return (
    <div className="feature">
      <FeatureHeader title="Administration" summary="What this deployment calls itself, how it is set up, and who has access to it." />
      <div className="admin-body">
        <section aria-labelledby="environment">
          <details className="section" open>
            <summary>
              <h2 id="environment">Environment</h2>
            </summary>
            <div className="admin-part">
              <p className="admin-intro">
                What this deployment calls itself, so that someone with more than one open can tell at a glance
                which one they are in. It is shown on the button at the top of the navigation. All of it is
                optional, and it is kept in the database: one that is restored from another deployment's backup
                says what that one said until it is changed here.
              </p>
              <EnvironmentCard />
            </div>
          </details>
        </section>

        <section aria-labelledby="engine-and-database">
          <details className="section" open>
            <summary>
              <h2 id="engine-and-database">Engine and database</h2>
            </summary>
            <div className="admin-part">
              {database.isPending && <Loading />}
              {database.isError && <ErrorNote error={database.error} onRetry={() => database.refetch()} />}
              {database.data && (
                <>
                  <p className="admin-intro">
                    This deployment runs on <strong>{database.data.engine}</strong> and keeps everything in one
                    database. The engine and the connection are settings of the host. They are shown here, and
                    changed in the host's configuration.
                  </p>
                  <DatabaseCard database={database.data} />
                </>
              )}
            </div>
          </details>
        </section>

        <section aria-labelledby="secrets">
          <details className="section" open>
            <summary>
              <h2 id="secrets">Secrets</h2>
            </summary>
            <div className="admin-part">
              <p className="admin-intro">
                The passwords, keys, and whatever else lets AbcDw into another system. A secret has a name, by
                which a connection says what it signs in with, and a value, which is never shown and never kept
                as it was typed.
              </p>
              <SecretsCard />
            </div>
          </details>
        </section>

        <section aria-labelledby="connection-kinds">
          <details className="section" open>
            <summary>
              <h2 id="connection-kinds">Connections to other servers</h2>
            </summary>
            <div className="admin-part">
              <p className="admin-intro">
                A connection says how to get into a server that holds data: where it is and which login to
                use. It is made, changed, and deleted here and nowhere else. The Data Sources page shows the
                connections there are and registers sources on them. What the database can connect to depends
                on its engine, on what is installed in it, and on what its login may do, and what a kind of
                connection needs is installed here too.
              </p>
              <ConnectionKindsCard />
              <ConnectionsCard />
            </div>
          </details>
        </section>

        <section aria-labelledby="planned">
          <h2 id="planned">Not built yet</h2>
          <PlannedParts
            parts={[
              {
                title: 'Access',
                description: 'Who can sign in, and what each person can see and change.',
              },
            ]}
          />
        </section>
      </div>
    </div>
  )
}
