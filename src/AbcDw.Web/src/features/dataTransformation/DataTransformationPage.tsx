import { useQuery } from '@tanstack/react-query'
import { Outlet } from 'react-router'
import { isNotSetUp } from '../../api/client'
import { listTransformations, transformationKeys } from '../../api/transformations'
import { Split } from '../../components/Split'
import { DatabaseNotSetUp } from '../../shell/DatabaseNotSetUp'
import { FeatureHeader } from '../../shell/FeatureHeader'
import { TransformationList } from './TransformationList'

/**
 * The Data Transformation feature: the transformations on the left, and on the right the
 * one that is open, the form that defines one, or the refresh runs. Until the database has
 * the tables that record transformations, the page says so in their place.
 */
export function DataTransformationPage() {
  // The list reads the same answer. Here it only tells whether there is anything to show.
  const transformations = useQuery({ queryKey: transformationKeys.all, queryFn: listTransformations })

  return (
    <div className="feature">
      <FeatureHeader
        title="Data Transformation"
        summary="The SQL that shapes what the sources hold into tables of the warehouse, and the refreshes that bring those tables up to date."
      />
      {isNotSetUp(transformations.error) ? (
        <DatabaseNotSetUp error={transformations.error} />
      ) : (
        <Split list={<TransformationList />}>
          <Outlet />
        </Split>
      )}
    </div>
  )
}
