import { useQuery } from '@tanstack/react-query'
import { NavLink, Outlet } from 'react-router'
import { isNotSetUp } from '../../api/client'
import { dataSourceKeys, listDataSources } from '../../api/dataSources'
import { DatabaseNotSetUp } from '../../shell/DatabaseNotSetUp'
import { FeatureHeader } from '../../shell/FeatureHeader'
import { PlannedParts } from '../../shell/PlannedFeature'
import { ConnectionList } from './ConnectionList'
import { DataSourceList } from './DataSourceList'

/** The parts of the feature, in the order a dataset depends on them from the bottom up. */
const tabs = [
  { to: '/data-sources/connections', label: 'Connections' },
  { to: '/data-sources/sources', label: 'Sources' },
]

/**
 * The Data Sources feature. It has three levels: a connection reaches a server, a source is
 * one collection of data, and a dataset is one table or view of a source. Sources, with
 * their datasets, and connections each have a tab. Until the database has the tables that
 * record them, the page says so in their place.
 */
export function DataSourcesPage() {
  // The list of sources reads the same answer. Here it only tells whether there is anything to show.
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
        <>
          <nav className="tabs feature-tabs" aria-label="Parts of Data Sources">
            {tabs.map((tab) => (
              <NavLink key={tab.to} to={tab.to} className={({ isActive }) => (isActive ? 'active' : undefined)}>
                {tab.label}
              </NavLink>
            ))}
          </nav>
          <Outlet />
        </>
      )}
    </div>
  )
}

/** The Sources tab: the list of sources, and beside it the one that is open with its datasets. */
export function SourcesTab() {
  return (
    <div className="split">
      <DataSourceList />
      <section className="split-main">
        <Outlet />
      </section>
    </div>
  )
}

/** The Connections tab: the list of connections, and beside it the one that is open. */
export function ConnectionsTab() {
  return (
    <div className="split">
      <ConnectionList />
      <section className="split-main">
        <Outlet />
      </section>
    </div>
  )
}

/** What is shown beside the list while no source is open: what a source is, and what is not built yet. */
export function SourcesHome() {
  return (
    <div className="explainer">
      <h2>No source selected</h2>
      <p>Pick a source on the left to see its datasets, or create a new one.</p>
      <p>
        A source is one collection of data, such as a database. Each dataset under it is a view, in a
        schema of the source's own, over a table or view that can be read in this database.
        Transformations read that view, so what supplies its rows can be replaced later without a
        transformation changing. Registering a dataset copies no rows.
      </p>

      <h2>Not built yet</h2>
      <p>For now a source reads the tables and views that are already in this database.</p>
      <PlannedParts
        parts={[
          {
            title: 'Sources on a connection',
            description: 'A database on a server that a connection reaches, with its tables read where they are.',
          },
        ]}
      />
    </div>
  )
}

/** What is shown beside the list while no connection is open: what a connection is, and what is not built yet. */
export function ConnectionsHome() {
  return (
    <div className="explainer">
      <h2>No connection selected</h2>
      <p>Pick a connection on the left, or make a new one.</p>
      <p>
        A connection says how to get into a server that holds data: where it is and which login to
        use. It is made once, however many sources are later read from that server. The database
        keeps the password with the connection. AbcDw passes it on, keeps no copy, and never shows it.
      </p>

      <h2>Not built yet</h2>
      <p>For now a connection goes to a PostgreSQL server. These kinds are planned.</p>
      <PlannedParts
        parts={[
          {
            title: 'SQL Server',
            description: 'A connection to a SQL Server.',
          },
          {
            title: 'Files',
            description: 'A folder, a share, or a bucket of files, whose rows are loaded into tables the warehouse keeps.',
          },
        ]}
      />
    </div>
  )
}
