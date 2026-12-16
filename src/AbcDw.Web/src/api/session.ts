import { api } from './client'

// The endpoints for signing in and out, with the shapes they return.

/**
 * What a user may do. Each role may do what the one before it may, and more: a consumer
 * reads, an engineer also changes what the warehouse holds, and an administrator also
 * changes the deployment itself.
 */
export type UserRole = 'Consumer' | 'Engineer' | 'Administrator'

/** The roles, the least first. */
export const userRoles: UserRole[] = ['Consumer', 'Engineer', 'Administrator']

/** What each role may do, in a sentence. */
export const roleSays: Record<UserRole, string> = {
  Consumer: 'Sees what the warehouse holds, and changes nothing.',
  Engineer: 'Also changes sources, references, transformations, and validations, and refreshes them.',
  Administrator: 'Also changes the deployment itself: its database, secrets, connections, and users.',
}

/** The user who is signed in. */
export interface SessionUser {
  /** The name that changes made by this user are recorded under. */
  name: string
  role: UserRole
  /** True when someone else chose the user's password, so that they do nothing until they have chosen another. */
  mustChangePassword: boolean
}

/** Who is signed in, and whether the deployment has anyone to sign in as. */
export interface Session {
  /** The user who is signed in, or null when nobody is. */
  user: SessionUser | null
  /** True when the deployment has no administrator who may sign in, so that its first one is to be made. */
  needsSetup: boolean
}

/** The shortest and the longest password a user can have, and the longest name. */
export const minPasswordLength = 12
export const maxPasswordLength = 200
export const maxUserNameLength = 100

/** Whether a new password that was typed twice can be sent: long enough, and the same both times. */
export const isChosenPassword = (password: string, again: string) =>
  password.length >= minPasswordLength && password === again

export const sessionKeys = {
  session: ['session'] as const,
}

export const getSession = () => api.get<Session>('/session')

export const signIn = (name: string, password: string) => api.post<Session>('/session', { name, password })

export const signOut = () => api.delete<void>('/session')

/** Gives the user who is signed in another password. Every session they have ends, and one begins here. */
export const changePassword = (current: string, replacement: string) =>
  api.put<Session>('/session/password', { current, replacement })

/** Makes the first administrator of a deployment that has none, with the setup code from the host's log. */
export const setUp = (code: string, name: string, password: string) =>
  api.post<Session>('/setup', { code, name, password })
