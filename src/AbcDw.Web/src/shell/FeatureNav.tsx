import { useQuery } from '@tanstack/react-query'
import type { ReactNode } from 'react'
import { NavLink } from 'react-router'
import { getMe, queryKeys } from '../api/references'
import { DatabaseIcon, FlowIcon, HierarchyIcon, SlidersIcon, TableIcon, UserIcon } from '../components/icons'

interface Feature {
  /** The address of the feature's page. */
  to: string
  label: string
  icon: ReactNode
}

/** The features of the application, in the order they are listed. */
const features: Feature[] = [
  { to: '/administration', label: 'Administration', icon: <SlidersIcon /> },
  { to: '/ontology', label: 'Ontology', icon: <HierarchyIcon /> },
  { to: '/data-sources', label: 'Data Sources', icon: <DatabaseIcon /> },
  { to: '/data-transformation', label: 'Data Transformation', icon: <FlowIcon /> },
  { to: '/reference-data', label: 'Reference Data', icon: <TableIcon /> },
]

/** The navigation on the left edge, which moves between the features of the application. */
export function FeatureNav() {
  const me = useQuery({ queryKey: queryKeys.me, queryFn: getMe, staleTime: Infinity })

  return (
    <nav className="feature-nav" aria-label="Features">
      <div className="brand">AbcDw</div>
      <ul>
        {features.map((feature) => (
          <li key={feature.to}>
            {/* On a narrow window only the icon is seen, so the label is also what pointing at it shows. */}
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
