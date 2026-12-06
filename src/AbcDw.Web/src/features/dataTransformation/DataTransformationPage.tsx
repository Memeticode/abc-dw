import { PlannedFeature } from '../../shell/PlannedFeature'

/** The Data Transformation feature: the views that shape the warehouse's tables, and their refreshes. */
export function DataTransformationPage() {
  return (
    <PlannedFeature
      title="Data Transformation"
      summary="The SQL views that shape imported data into warehouse tables, and the refreshes that keep those tables up to date."
      parts={[
        {
          title: 'Transformations',
          description:
            "The input views, written in the engine's own SQL, and the warehouse table each one is materialized into.",
        },
        {
          title: 'Dependencies',
          description: 'Which transformations read which, and so the order they are refreshed in.',
        },
        {
          title: 'Refreshes',
          description: 'When each table was last refreshed, and what failed.',
        },
      ]}
    />
  )
}
