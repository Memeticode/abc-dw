import { Outlet } from 'react-router'
import { FeatureHeader } from '../../shell/FeatureHeader'
import { ReferenceList } from './ReferenceList'

/** The Reference Data feature: the list of references, and beside it the one that is open. */
export function ReferenceDataPage() {
  return (
    <div className="feature">
      <FeatureHeader
        title="Reference Data"
        summary="The tables of fixed values that the warehouse's data refers to, each with a history of its changes."
      />
      <div className="split">
        <ReferenceList />
        <section className="split-main">
          <Outlet />
        </section>
      </div>
    </div>
  )
}
