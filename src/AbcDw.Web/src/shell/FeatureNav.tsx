import { useQuery } from '@tanstack/react-query'
import { useState, useSyncExternalStore } from 'react'
import type { ReactNode } from 'react'
import { NavLink } from 'react-router'
import { getMe, queryKeys } from '../api/references'
import {
  DatabaseIcon,
  FlowIcon,
  HierarchyIcon,
  SlidersIcon,
  TableIcon,
  UserIcon,
  WarehouseIcon,
} from '../components/icons'

interface Feature {
  /** The address of the feature's page. */
  to: string
  label: string
  icon: ReactNode
}

/** The features of the application, in the order they are listed. */
const features: Feature[] = [
  { to: '/administration', label: 'Administration', icon: <SlidersIcon /> },
  { to: '/reference-data', label: 'Reference Data', icon: <TableIcon /> },
  { to: '/data-sources', label: 'Data Sources', icon: <DatabaseIcon /> },
  { to: '/data-transformation', label: 'Data Transformation', icon: <FlowIcon /> },
  { to: '/ontology', label: 'Ontology', icon: <HierarchyIcon /> },
]

/** Where the choice to collapse or expand the navigation is kept between visits. */
const collapsedKey = 'abcdw.nav.collapsed'

/** A window this narrow collapses the navigation unless the user has chosen otherwise. */
const narrowWindow = window.matchMedia('(max-width: 900px)')

function subscribeToNarrowWindow(onChange: () => void) {
  narrowWindow.addEventListener('change', onChange)
  return () => narrowWindow.removeEventListener('change', onChange)
}

/** The user's own choice, or null when the navigation follows the width of the window. */
function readChoice(): boolean | null {
  try {
    const stored = localStorage.getItem(collapsedKey)
    return stored === null ? null : stored === 'true'
  } catch {
    return null
  }
}

function storeChoice(choice: boolean | null) {
  try {
    if (choice === null) localStorage.removeItem(collapsedKey)
    else localStorage.setItem(collapsedKey, String(choice))
  } catch {
    // Storage is unavailable: the choice lasts for this visit only.
  }
}

/** The navigation on the left edge, which moves between the features of the application. */
export function FeatureNav() {
  const me = useQuery({ queryKey: queryKeys.me, queryFn: getMe, staleTime: Infinity })
  const isNarrow = useSyncExternalStore(subscribeToNarrowWindow, () => narrowWindow.matches)
  const [choice, setChoice] = useState(readChoice)
  const collapsed = choice ?? isNarrow

  function toggle() {
    // A choice that matches what the window would do anyway is no choice: follow the window again.
    const next = !collapsed === isNarrow ? null : !collapsed
    setChoice(next)
    storeChoice(next)
  }

  return (
    <nav className={collapsed ? 'feature-nav collapsed' : 'feature-nav'} aria-label="Features">
      {/* The name of the application is also what collapses and expands the navigation. */}
      <button
        type="button"
        className="brand"
        aria-expanded={!collapsed}
        title={collapsed ? 'Expand the navigation' : 'Collapse the navigation'}
        onClick={toggle}
      >
        <WarehouseIcon />
        <span>AbcDw</span>
      </button>
      <ul>
        {features.map((feature) => (
          <li key={feature.to}>
            {/* When collapsed only the icon is seen, so the label is also what pointing at it shows. */}
            <NavLink
              to={feature.to}
              title={feature.label}
              className={({ isActive }) => (isActive ? 'active' : undefined)}
            >
              {feature.icon}
              <span>{feature.label}</span>
            </NavLink>
          </li>
        ))}
      </ul>
      {me.data && (
        <div
          className="nav-user"
          title={
            me.data.isSignedIn
              ? 'Changes you make are recorded under this name.'
              : 'There is no sign-in yet. Every change is recorded under this name.'
          }
        >
          <UserIcon />
          <span>{me.data.name}</span>
        </div>
      )}
    </nav>
  )
}
