import type { ReactNode } from 'react'
import { NavLink } from 'react-router'
import { ChatIcon, DatabaseIcon, KeyIcon, ServerIcon, TagIcon, UserIcon } from '../../components/icons'

/** A section of the Administration page, which the list leads to. */
interface Section {
  /** The address of the section, under the feature's own. */
  to: string
  title: string
  icon: ReactNode
}

/** The sections, in the order they are listed. The feature opens on the first. */
const sections: Section[] = [
  { to: '/administration/engine', title: 'Engine', icon: <DatabaseIcon /> },
  { to: '/administration/environment', title: 'Environment', icon: <TagIcon /> },
  { to: '/administration/users', title: 'Users', icon: <UserIcon /> },
  { to: '/administration/secrets', title: 'Secrets', icon: <KeyIcon /> },
  { to: '/administration/agents', title: 'Agents', icon: <ChatIcon /> },
  { to: '/administration/connections', title: 'Connections', icon: <ServerIcon /> },
]

/**
 * The sections of the Administration page, as headings of the pane like those of the other
 * features' lists. Each opens beside the list.
 */
export function AdministrationList() {
  return (
    <aside className="list-pane admin-sections" aria-label="Sections of Administration">
      {sections.map((section) => (
        <h2 key={section.to} className="list-pane-section">
          <NavLink
            to={section.to}
            className={({ isActive }) => (isActive ? 'active list-pane-heading' : 'list-pane-heading')}
          >
            <span className="tree-toggle">{section.icon}</span>
            {section.title}
          </NavLink>
        </h2>
      ))}
    </aside>
  )
}
