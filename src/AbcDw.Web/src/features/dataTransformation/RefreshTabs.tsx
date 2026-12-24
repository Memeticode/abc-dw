import { Link, useLocation } from 'react-router'

/**
 * The two views of refreshing: the schedules that start runs by themselves, which come first
 * and are what Refresh opens on, and the runs there were.
 */
export function RefreshTabs() {
  const onSchedules = useLocation().pathname.replace(/\/$/, '').endsWith('/schedules')
  return (
    <nav className="tabs" aria-label="Views of refreshing">
      <Link
        to="/data-transformation/schedules"
        className={onSchedules ? 'active' : undefined}
        aria-current={onSchedules ? 'page' : undefined}
      >
        Schedules
      </Link>
      <Link
        to="/data-transformation/runs"
        className={onSchedules ? undefined : 'active'}
        aria-current={onSchedules ? undefined : 'page'}
      >
        Runs
      </Link>
    </nav>
  )
}
