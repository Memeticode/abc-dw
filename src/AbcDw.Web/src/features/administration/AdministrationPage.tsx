import { PlannedFeature } from '../../shell/PlannedFeature'

/** The Administration feature: how the deployment is set up, and who has access to it. */
export function AdministrationPage() {
  return (
    <PlannedFeature
      title="Administration"
      summary="How this deployment is set up, and who has access to it."
      parts={[
        {
          title: 'Engine and databases',
          description:
            'The engine the deployment runs on, PostgreSQL or SQL Server, and the connections to its two databases, AbcDwCatalog and AbcDwData.',
        },
        {
          title: 'Access',
          description: 'Who can sign in, and what each person can see and change.',
        },
      ]}
    />
  )
}
