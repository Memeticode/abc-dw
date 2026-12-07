import { useQuery } from '@tanstack/react-query'
import { administrationKeys, getDatabase } from '../../api/administration'
import { ErrorNote, Loading } from '../../components/Feedback'
import { FeatureHeader } from '../../shell/FeatureHeader'
import { PlannedParts } from '../../shell/PlannedFeature'
import { ConnectionKindsCard } from './ConnectionKindsCard'
import { DatabaseCard } from './DatabaseCard'

/** The Administration feature: how the deployment is set up, and who has access to it. */
export function AdministrationPage() {
  const database = useQuery({ queryKey: administrationKeys.database, queryFn: getDatabase })

  return (
    <div className="feature">
      <FeatureHeader title="Administration" summary="How this deployment is set up, and who has access to it." />
      <div className="admin-body">
        <section aria-labelledby="engine-and-database">
          <h2 id="engine-and-database">Engine and database</h2>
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
        </section>

        <section aria-labelledby="connection-kinds">
          <h2 id="connection-kinds">Connections to other servers</h2>
          <p className="admin-intro">
            What the database can connect to depends on its engine, on what is installed in it, and on what
            its login may do. What a kind of connection needs is installed here. The connections themselves
            are made on the Data Sources page.
          </p>
          <ConnectionKindsCard />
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
