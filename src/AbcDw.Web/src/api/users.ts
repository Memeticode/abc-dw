import { api } from './client'
import type { UserRole } from './session'

// The endpoints for the deployment's users, with the shapes they return. A password is sent,
// and is part of no answer. A user signs in one way: with a password, with a sign-in method,
// or, for an API user, which stands for a system that is no browser, with a token. A token is
// part of one answer, the one to the request that made it.

/** Someone who may sign in to the deployment. */
export interface User {
  /** What the user is called, which is what their changes are recorded under. */
  name: string
  role: UserRole
  /**
   * True when the user's sign-in method gives roles for the provider's groups: their role is what
   * the provider said when they last signed in, and is changed there.
   */
  roleIsFromProvider: boolean
  /** False for a user who is kept and may not sign in. */
  isEnabled: boolean
  /** True for the user who asked. */
  isYou: boolean
  hasPassword: boolean
  /** Whether the user has to choose another password when they next sign in. */
  mustChangePassword: boolean
  /** Until when the user is held back after too many wrong passwords, or null when they are not. */
  lockedUntil: string | null
  /** True when the user has a password that is not taken, because passwords are for administrators alone and they are none. */
  passwordIsNotTaken: boolean
  /** The ID of the sign-in method the user signs in with, or null for one who signs in with a password. */
  signInMethod: string | null
  /** What that method is called. */
  signInMethodName: string | null
  /** What the method's provider calls the user, by which they are told the first time they come. */
  nameAtProvider: string | null
  /** When the user first came through the provider, or null when they have not yet. */
  linkedAt: string | null
  createdAt: string
  /** Who added the user, when that is known. For one who was made when they first signed in, `sign-in method` and its ID. */
  createdBy: string | null
  changedAt: string
  changedBy: string | null
  /** The tokens a system signs in with as the user, in the order they were made. None for someone who signs in themselves. */
  tokens: UserToken[]
  /** The first token of an API user, in the answer to the request that added it, and null everywhere else. */
  issuedToken: string | null
}

/** A token a system signs in with: everything of it but the token, which was shown once, when it was made. */
export interface UserToken {
  id: string
  /** What it is for, such as the system that was given it. */
  label: string
  createdAt: string
  createdBy: string | null
  expiresAt: string
  /** When it was last signed in with, to within a few minutes, or null when it never was. */
  lastUsedAt: string | null
  isExpired: boolean
  /** Whether it expires within two weeks. */
  expiresSoon: boolean
}

/** A token that was just made: the token, shown this once, and what is kept of it. */
export interface IssuedUserToken {
  token: string
  kept: UserToken
}

/** For how many days a token can be made to last, and for how many it lasts when nothing is said. */
export const tokenLifetimes = [30, 90, 365] as const
export type TokenLifetime = (typeof tokenLifetimes)[number]
export const defaultTokenLifetime: TokenLifetime = 90

/** The longest label of a token. */
export const maxTokenLabelLength = 100

/** Whether a user is an API user: one that a system signs in as, with a token. It keeps at least one. */
export const isApiUser = (user: User) => user.tokens.length > 0

export const userKeys = {
  all: ['users'] as const,
}

export const getUsers = () => api.get<User[]>('/administration/users')

/** What a new user signs in with: a password to sign in with once, or a sign-in method and what its provider calls them. */
export type WayIn = { password: string } | { signInMethod: string; nameAtProvider: string | null }

/** Adds a user with a role and what they sign in with. */
export const addUser = (name: string, role: UserRole, way: WayIn) => api.post<User>('/administration/users', { name, role, ...way })

/** Gives a user another role, or lets them sign in or not, which ends the sessions they have. */
export const changeUser = (name: string, role: UserRole, isEnabled: boolean) =>
  api.put<User>(`/administration/users/${encodeURIComponent(name)}`, { role, isEnabled })

/**
 * Gives a user another password to sign in with once, which ends the sessions they have. One
 * who signed in with a sign-in method signs in with the password from then on.
 */
export const setUserPassword = (name: string, password: string) =>
  api.put<User>(`/administration/users/${encodeURIComponent(name)}/password`, { password })

/**
 * Has a user sign in with a sign-in method from now on, under what its provider calls them.
 * Their password stops working, and the sessions they have end.
 */
export const setUserSignInMethod = (name: string, method: string, nameAtProvider: string | null) =>
  api.put<User>(`/administration/users/${encodeURIComponent(name)}/sign-in-method`, { method, nameAtProvider })

export const removeUser = (name: string) => api.delete<void>(`/administration/users/${encodeURIComponent(name)}`)

/** Adds an API user with its first token, which the answer shows once, as `issuedToken`. */
export const addApiUser = (name: string, role: UserRole, label: string, expiresInDays: TokenLifetime) =>
  api.post<User>('/administration/users', { name, role, token: { label, expiresInDays } })

/** Makes another token for an API user, and answers with it, this once. */
export const createUserToken = (name: string, label: string, expiresInDays: TokenLifetime) =>
  api.post<IssuedUserToken>(`/administration/users/${encodeURIComponent(name)}/tokens`, { label, expiresInDays })

/** Takes a token away. Whatever signed in with it is refused from then on. */
export const revokeUserToken = (name: string, id: string) =>
  api.delete<void>(`/administration/users/${encodeURIComponent(name)}/tokens/${encodeURIComponent(id)}`)
