import { createContext, useContext } from 'react'
import type { SessionUser } from '../api/session'

// Who is signed in, as the pages of the application read it. The gate that lets someone in
// puts it there, so a page is never shown without it.

/** The user who is signed in, for everything the gate has let them into. */
export const SessionContext = createContext<SessionUser | null>(null)

/** The user who is signed in. */
export function useUser(): SessionUser {
  const user = useContext(SessionContext)
  if (user === null) {
    throw new Error('Nobody is signed in: this is shown only to someone who is.')
  }

  return user
}

/** What the user who is signed in may do, which says what a page offers them. The API holds them to it either way. */
export interface Allowed {
  /** To change what the warehouse holds: an engineer, or an administrator. */
  change: boolean
  /** To read how the deployment is set up: an engineer, or an administrator. */
  seeAdministration: boolean
  /** To change the deployment itself: an administrator. */
  administer: boolean
}

export function useAllowed(): Allowed {
  const { role } = useUser()
  return {
    change: role !== 'Consumer',
    seeAdministration: role !== 'Consumer',
    administer: role === 'Administrator',
  }
}
