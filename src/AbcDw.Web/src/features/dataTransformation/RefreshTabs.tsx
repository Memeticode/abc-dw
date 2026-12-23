import { Link, useLocation } from 'react-router'

/** The two views of refreshing: the runs there were, and the schedules that start runs by themselves. */
export function RefreshTabs() {
  const onSchedules = useLocation().pathname.replace(/\/$/, '').endsWith('/schedules')
  return (
    <nav className="tabs" aria-label="Views of refreshing">
      <Link to="/data-transformation" className={onSchedules ? undefined : 'active'} aria-current={onSchedules ? undefined : 'page'}>
        Runs
      </Link>
      <Link
        to="/data-transformation/schedules"
        className={onSchedules ? 'active' : undefined}
        aria-current={onSchedules ? 'page' : undefined}
      >
        Schedules
      </Link>
    </nav>
  )
}
