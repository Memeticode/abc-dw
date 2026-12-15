import { useQuery } from '@tanstack/react-query'
import { useState, useSyncExternalStore } from 'react'
import { NavLink } from 'react-router'
import { getMe, queryKeys } from '../api/references'
import { UserIcon } from '../components/icons'
import { Brand } from './Brand'
import { colorClassOf, nameOf, shownTagOf, useEnvironment } from './environment'
import { features } from './features'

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
  const environment = useEnvironment()

  // Collapsed, only the mark is seen, and a long name is cut short, so pointing at it says all of it.
  const calledInFull = [nameOf(environment), shownTagOf(environment)].filter((part) => part !== null).join(' · ')

  function toggle() {
    // A choice that matches what the window would do anyway is no choice: follow the window again.
    const next = !collapsed === isNarrow ? null : !collapsed
    setChoice(next)
    storeChoice(next)
  }

  return (
    <nav className={collapsed ? 'feature-nav collapsed' : 'feature-nav'} aria-label="Features">
      {/* What the deployment is called is also what collapses and expands the navigation. */}
      <button
        type="button"
        className={`brand${colorClassOf(environment)}`}
        aria-expanded={!collapsed}
        title={`${calledInFull}. ${collapsed ? 'Expand the navigation' : 'Collapse the navigation'}`}
        onClick={toggle}
      >
        <Brand environment={environment} />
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
