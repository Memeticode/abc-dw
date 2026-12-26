import type { AgentOpenPage } from '../../api/agent'
import { pageNameOf } from '../../shell/pageTitle'

// The page the user has open as they write to the agent, which the agent is told with what
// they wrote: its address, and what it is called. Nothing of what the page shows is told.

/** The longest address of a page the deployment keeps with a message. */
const maxAddressLength = 500

/** The longest title of a page the deployment keeps with a message. */
const maxTitleLength = 300

/**
 * The page at an address, as the agent is told it, or null where there is nothing to tell: an
 * address that is no page of the application, or one the deployment would not keep. A message
 * is then sent without one, and is answered all the same.
 */
export function openPageOf(pathname: string, search: string): AgentOpenPage | null {
  const title = pageNameOf(pathname, search)
  const address = `${pathname}${search}`
  if (title === null || address.length > maxAddressLength || !/^\/\S*$/.test(address)) return null

  // A title is on one line, and has an end.
  return { address, title: title.replace(/\s+/g, ' ').slice(0, maxTitleLength) }
}
