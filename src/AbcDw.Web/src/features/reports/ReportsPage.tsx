import { useQuery } from '@tanstack/react-query'
import { Outlet } from 'react-router'
import { isNotSetUp } from '../../api/client'
import { listReports, reportKeys } from '../../api/reports'
import { Split } from '../../components/Split'
import { DatabaseNotSetUp } from '../../shell/DatabaseNotSetUp'
import { FeatureHeader } from '../../shell/FeatureHeader'
import { ReportList } from './ReportList'

/**
 * The Reports feature: the reports there are on the left, and the one that is open on the
 * right. Until the database has the tables that keep reports, the page says so in their place.
 */
export function ReportsPage() {
  // The list reads the same answer. Here it only tells whether there is anything to show.
  const reports = useQuery({ queryKey: reportKeys.list, queryFn: listReports })

  return (
    <div className="feature">
      <FeatureHeader
        title="Reports"
        summary="What the semantic layer says of the data, laid out to be read: numbers, and tables whose rows open into the rows under them."
      />
      {isNotSetUp(reports.error) ? (
        <DatabaseNotSetUp error={reports.error} />
      ) : (
        <Split list={<ReportList />}>
          <Outlet />
        </Split>
      )}
    </div>
  )
}
