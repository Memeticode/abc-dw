import { useQuery } from '@tanstack/react-query'
import { Outlet } from 'react-router'
import { isNotSetUp } from '../../api/client'
import { dataSourceKeys, listDataSources } from '../../api/dataSources'
import { DatabaseNotSetUp } from '../../shell/DatabaseNotSetUp'
import { FeatureHeader } from '../../shell/FeatureHeader'
import { PlannedParts } from '../../shell/PlannedFeature'
import { DataSourceList } from './DataSourceList'

/**
 * The Data Sources feature: the list of data sources, and beside it the one that is open with
 * its datasets. Until the database has the tables that record them, the page says so in their place.
 */
export function DataSourcesPage() {
  // The list pane reads the same answer. Here it only tells whether there is a list to show.
  const sources = useQuery({ queryKey: dataSourceKeys.all, queryFn: listDataSources })

  return (
    <div className="feature">
      <FeatureHeader
        title="Data Sources"
        summary="Where the data that transformations read comes from. Each dataset of a source is read under a name that stays the same."
      />
      {isNotSetUp(sources.error) ? (
        <DatabaseNotSetUp error={sources.error} />
      ) : (
        <div className="split">
          <DataSourceList />
          <section className="split-main">
            <Outlet />
          </section>
        </div>
      )}
    </div>
  )
}

/** What is shown beside the list while no data source is open: what a data source is, and what is not built yet. */
export function DataSourcesHome() {
  return (
    <div className="explainer">
      <h2>No data source selected</h2>
      <p>Pick a data source on the left to see its datasets, or create a new one.</p>
      <p>
        A data source says where data comes from. Each dataset under it is a view, in a schema of the
        source's own, over a table or view that can already be read in this database. Transformations
        read that view, so what supplies its rows can be replaced later without a transformation
        changing. Registering a dataset copies no rows.
      </p>

      <h2>Not built yet</h2>
      <p>For now a dataset is made from what is already in this database. These ways to reach data are planned.</p>
      <PlannedParts
        parts={[
          {
            title: 'Another PostgreSQL server',
            description: 'Tables on another PostgreSQL server, read where they are.',
          },
          {
            title: 'SQL Server',
            description: 'Tables on a SQL Server, read where they are.',
          },
          {
            title: 'Files',
            description: 'Files whose rows are loaded into tables the warehouse keeps.',
          },
        ]}
      />
    </div>
  )
}
