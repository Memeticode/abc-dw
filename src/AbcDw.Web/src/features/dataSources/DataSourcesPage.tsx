import { useQuery } from '@tanstack/react-query'
import { Link, Outlet } from 'react-router'
import { isNotSetUp } from '../../api/client'
import { dataSourceKeys, listDataSources } from '../../api/dataSources'
import { Split } from '../../components/Split'
import { DatabaseNotSetUp } from '../../shell/DatabaseNotSetUp'
import { FeatureHeader } from '../../shell/FeatureHeader'
import { PlannedParts } from '../../shell/PlannedFeature'
import { useAllowed } from '../../shell/session'
import { SourceTree } from './SourceTree'

/**
 * The Data Sources feature. It has three levels: a connection reaches a server, a source is
 * one collection of data on it, and a dataset is one table or view of a source. The tree on
 * the left shows all three, and what is picked in it is open on the right. Above the tree is
 * the heading that opens where connections are managed. Until the database has the tables
 * that record them, the page says so in their place.
 */
export function DataSourcesPage() {
  // The tree reads the same answer. Here it only tells whether there is anything to show.
  const sources = useQuery({ queryKey: dataSourceKeys.all, queryFn: listDataSources })

  return (
    <div className="feature">
      <FeatureHeader
        title="Data Sources"
        summary="Where the data that transformations read comes from: connections to servers, sources, and the datasets of each source."
      />
      {isNotSetUp(sources.error) ? (
        <DatabaseNotSetUp error={sources.error} />
      ) : (
        <Split list={<SourceTree />}>
          <Outlet />
        </Split>
      )}
    </div>
  )
}

/** What is shown beside the tree while nothing is open: what its three levels are, and what is not built yet. */
export function DataSourcesHome() {
  const allowed = useAllowed()

  return (
    <div className="explainer">
      <h2>Nothing selected</h2>
      <p>Pick a connection, a source, or a dataset on the left.</p>
      <p>
        A <strong>connection</strong> says how to get into a server that holds data. It is made once,
        however many sources are later read from that server. An administrator makes, changes, and deletes
        connections
        {allowed.seeAdministration && (
          <>
            {' '}
            under <Link to="/data-sources/connections">Connections</Link>, at the top of the list on the left
          </>
        )}
        . In the tree each is shown with the databases of its server, and read through. This database is a
        connection that is built in.
      </p>
      <p>
        A <strong>source</strong> is one collection of data on a connection: this database, or one database
        on another server. Opening a connection on the left shows its sources and, in grey, the databases
        of its server that are no source yet.
      </p>
      <p>
        A <strong>dataset</strong> is one table or view of a source, registered as a view in a schema of the
        source's own. Transformations read that view, so what supplies its rows can be replaced later
        without a transformation changing. Registering copies no rows: a table on another server is read
        where it is, each time the view is read. Opening a source shows its datasets and, under “Not
        registered”, the tables and views that could become one. Any of those can be looked at before it
        is registered, and several can be registered at once.
      </p>

      <h2>Not built yet</h2>
      <p>
        For now a connection goes to a PostgreSQL server or a SQL Server, and every dataset is read where its rows
        are.
      </p>
      <PlannedParts
        parts={[
          {
            title: 'Files',
            description: 'A folder, a share, or a bucket of files, whose rows are loaded into tables the warehouse keeps.',
          },
          {
            title: 'Datasets that are loaded',
            description: 'Rows that are copied into tables the warehouse keeps, and brought up to date on request.',
          },
        ]}
      />
    </div>
  )
}
