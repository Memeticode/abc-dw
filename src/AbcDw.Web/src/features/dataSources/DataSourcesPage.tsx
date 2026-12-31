import { useQuery } from '@tanstack/react-query'
import { Navigate, Outlet } from 'react-router'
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
 * the heading that opens where connections are managed, which is what the feature opens on.
 * Until the database has the tables that record them, the page says so in their place.
 */
export function DataSourcesPage() {
  // The tree reads the same answer. Here it only tells whether there is anything to show.
  const sources = useQuery({ queryKey: dataSourceKeys.all, queryFn: listDataSources })

  return (
    <div className="feature">
      <FeatureHeader
        title="Data Sources"
        summary="Where the data that transformations read comes from: connections to servers and directories, sources of databases and of files, and the datasets of each source."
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

/**
 * What the feature opens on, beside the tree, before anything is picked in it: where
 * connections are managed, for those who are shown that, as the heading at the top of the list
 * would open it, and for a consumer, who is not, what the three levels are.
 */
export function DataSourcesStart() {
  const allowed = useAllowed()
  return allowed.seeAdministration ? <Navigate to="/data-sources/connections" replace /> : <DataSourcesHome />
}

/**
 * What a consumer is shown beside the tree while nothing is open: what its three levels are,
 * and what is not built yet. It says nothing of where connections are managed, which a
 * consumer is not shown.
 */
function DataSourcesHome() {
  return (
    <div className="explainer">
      <h2>Nothing selected</h2>
      <p>Pick a connection, a source, or a dataset on the left.</p>
      <p>
        A <strong>connection</strong> says how to get into a server that holds data, or which directory of
        files the host reads. It is made once, however many sources are later read through it, and an
        administrator makes, changes, and deletes it. This database is a connection that is built in.
      </p>
      <p>
        A <strong>source</strong> is one collection of data on a connection. The tree has them in two
        groups. Under Databases a source is this database, or one database on another server: opening a
        connection shows its sources and, in grey, the databases of its server that are no source yet. Under
        Files a source is one feed of files, and each is a row of its own.
      </p>
      <p>
        A <strong>dataset</strong> is one table or view of a source, registered as a view in a schema of the
        source's own. Transformations read that view, so what supplies its rows can be replaced later
        without a transformation changing. Registering copies no rows: a table on another server is read
        where it is, each time the view is read. Opening a source shows its datasets and, under “Not
        registered”, the tables and views that could become one. Any of those can be looked at before it
        is registered, and several can be registered at once.
      </p>
      <p>
        A <strong>source of files</strong> is one feed: the files of one directory that a pattern takes, such
        as each day&rsquo;s orders, read as delimited text such as CSV into one table. It is made in one go, with
        the control beside Files: where the files are, which of them, how they are read, and their columns.
        Its rows are a copy, kept in the warehouse and brought up to date when the source is loaded, which its
        page does and says the freshness of. Another kind of file in the same directory is a source of its own,
        and SQL reads each as <span className="mono">source_orders.orders</span>.
      </p>

      <h2>Not built yet</h2>
      <p>
        For now a connection goes to a PostgreSQL server, a SQL Server, or a directory the host reads, and a
        source of files is loaded from its own page, where one file that cannot be read keeps the whole load back.
      </p>
      <PlannedParts
        parts={[
          {
            title: 'Files from elsewhere',
            description: 'A bucket of files, files that are uploaded here, and formats other than delimited text.',
          },
          {
            title: 'Checking files before they are loaded',
            description:
              'A step that reads the files a load would take and says everything that is wrong with each, without loading, and rules of your own that a file has to meet.',
          },
          {
            title: 'Where a file goes afterwards',
            description: 'A directory a file is moved to once it is loaded, and one for a file that was refused.',
          },
          {
            title: 'Loads with a refresh',
            description: 'A source of files that is loaded as part of a refresh run or a schedule, before the transformations that read it.',
          },
        ]}
      />
    </div>
  )
}
