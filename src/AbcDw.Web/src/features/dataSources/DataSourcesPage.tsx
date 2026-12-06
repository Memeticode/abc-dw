import { PlannedFeature } from '../../shell/PlannedFeature'

/** The Data Sources feature: the systems outside the warehouse that its data is imported from. */
export function DataSourcesPage() {
  return (
    <PlannedFeature
      title="Data Sources"
      summary="The systems outside the warehouse that its data is imported from."
      parts={[
        {
          title: 'Sources',
          description:
            'The systems that data is imported from, such as an ERP, each reached as a linked server on SQL Server or through foreign tables on PostgreSQL.',
        },
        {
          title: 'Source tables',
          description: 'The tables of each source that the import transformations read.',
        },
      ]}
    />
  )
}
