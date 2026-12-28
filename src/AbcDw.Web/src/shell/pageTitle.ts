import { matchPath } from 'react-router'
import { features } from './features'

// What the browser's tab says for an address of the application: what is open, the feature it
// belongs to, and what the deployment is called, the nearest first, so that the start of it
// tells tabs apart, and the end of it tells one deployment's tabs from another's. What is open
// is also what the agent is told of where its user is, without the deployment's name.

/** What stands between the parts of a title. */
const separator = ' · '

/** A view that has something of its own to say in the title, besides the feature it belongs to. */
interface View {
  /** The address of the view, with a colon before each part that names something. */
  path: string
  /** What the view is of, the nearest first, from the names in its address. Nothing for a view that is the feature's own. */
  says: (names: Record<string, string>) => string[]
  /** Whether the view has tabs, of which the address names the one that is open as `tab`. */
  tabbed?: boolean
}

/**
 * The views, by their addresses, as the routes of the application have them. A view that is
 * not here is titled by its feature alone when it is the feature's own page, and as a page
 * that does not exist otherwise.
 */
const views: View[] = [
  { path: '/administration/engine', says: () => ['Engine'] },
  { path: '/administration/environment', says: () => ['Environment'] },
  { path: '/administration/users', says: () => ['Users'] },
  { path: '/administration/secrets', says: () => ['Secrets'] },
  { path: '/administration/agents', says: () => ['Agents'] },
  // The address connections were managed at once, which leads on to where they are now.
  { path: '/administration/connections', says: () => [] },
  // The address that leads on to the feature's own page.
  { path: '/data-sources/sources', says: () => [] },
  { path: '/data-sources/connections', says: () => ['Connections'] },
  { path: '/data-sources/sources/:sourceId', says: ({ sourceId }) => [sourceId], tabbed: true },
  {
    path: '/data-sources/sources/:sourceId/datasets/:datasetId',
    says: ({ sourceId, datasetId }) => [datasetId, sourceId],
    tabbed: true,
  },
  {
    path: '/data-sources/sources/:sourceId/relations/:schema/:name',
    says: ({ sourceId, schema, name }) => [`${schema}.${name}`, sourceId],
    tabbed: true,
  },
  { path: '/data-sources/connections/this-database', says: () => ['This database'] },
  { path: '/data-sources/connections/:connectionId', says: ({ connectionId }) => [connectionId] },
  // The address that leads on to the graph, which the feature opens on.
  { path: '/data-transformation', says: () => [] },
  { path: '/data-transformation/schedules', says: () => ['Refresh schedules'] },
  { path: '/data-transformation/runs', says: () => ['Refresh runs'] },
  { path: '/data-transformation/graph', says: () => ['Graph'] },
  { path: '/data-transformation/metadata', says: () => ['Metadata'] },
  { path: '/data-transformation/new', says: () => ['New transformation'] },
  { path: '/data-transformation/runs/:runId', says: () => ['Refresh run'] },
  { path: '/data-transformation/transformations/:id', says: ({ id }) => [id], tabbed: true },
  { path: '/data-transformation/transformations/:id/change', says: ({ id }) => [id, 'Change'] },
  { path: '/reference-data/:id', says: ({ id }) => [id], tabbed: true },
  { path: '/semantic-layer/entities/:id', says: ({ id }) => [id], tabbed: true },
  { path: '/semantic-layer/populations/:id', says: ({ id }) => [id], tabbed: true },
  { path: '/reports/new', says: () => ['New report'] },
  { path: '/reports/view/:id', says: ({ id }) => [id], tabbed: true },
]

/**
 * The tab the address names, as it is labelled, or null when it names none and the view is
 * on its first tab. A tab is labelled with its name in the address, with a capital.
 */
function tabOf(search: string): string | null {
  const tab = new URLSearchParams(search).get('tab')
  return tab !== null && /^[a-z]+$/.test(tab) ? tab[0].toUpperCase() + tab.slice(1) : null
}

/**
 * What the page at an address is of, the nearest first, down to the feature it belongs to:
 * nothing before anything is open, and null for an address that is no page of the application.
 */
function partsOf(pathname: string, search: string): string[] | null {
  const path = pathname.length > 1 ? pathname.replace(/\/+$/, '') : pathname
  if (path === '/') return []

  const feature = features.find((each) => path === each.to || path.startsWith(`${each.to}/`))
  const ending = feature ? [feature.label] : []
  for (const view of views) {
    const match = matchPath({ path: view.path, end: true }, path)
    if (match === null) continue

    const parts = view.says(match.params as Record<string, string>)
    const tab = view.tabbed ? tabOf(search) : null

    // The tab comes after what it is a tab of, and before where that belongs.
    return [...parts.slice(0, 1), ...(tab === null ? [] : [tab]), ...parts.slice(1), ...ending]
  }

  return feature && path === feature.to ? ending : null
}

/**
 * What the page at an address is called by itself, without what the deployment is called: for
 * example `sales · Rows · Data Transformation`. Null before anything is open, and for an
 * address that is no page of the application.
 */
export function pageNameOf(pathname: string, search: string): string | null {
  const parts = partsOf(pathname, search)
  return parts === null || parts.length === 0 ? null : parts.join(separator)
}

/**
 * The title for an address: for example `sales · Rows · Data Transformation · AbcDw` for the
 * rows of a transformation, `Reference Data · AbcDw` for a feature's own page, and the
 * application alone before anything is open.
 *
 * @param application What every title ends with: the name the deployment goes by, with its
 * tag where it shows one, such as `Marketing DW (staging)`.
 */
export function titleOf(pathname: string, search: string, application: string): string {
  const parts = partsOf(pathname, search)
  return (parts === null ? ['There is no such page', application] : [...parts, application]).join(separator)
}
