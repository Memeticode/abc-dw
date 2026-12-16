import { api } from './client'
import type { UserRole } from './session'

// The endpoints for the deployment's users, with the shapes they return. A password is sent,
// and is part of no answer.

/** Someone who may sign in to the deployment. */
export interface User {
  /** What the user is called, which is what their changes are recorded under. */
  name: string
  role: UserRole
  /** False for a user who is kept and may not sign in. */
  isEnabled: boolean
  /** True for the user who asked. */
  isYou: boolean
  hasPassword: boolean
  /** Whether the user has to choose another password when they next sign in. */
  mustChangePassword: boolean
  /** Until when the user is held back after too many wrong passwords, or null when they are not. */
  lockedUntil: string | null
  createdAt: string
  createdBy: string | null
  changedAt: string
  changedBy: string | null
}

export const userKeys = {
  all: ['users'] as const,
}

export const getUsers = () => api.get<User[]>('/administration/users')

/** Adds a user with a role and a password to sign in with once. */
export const addUser = (name: string, role: UserRole, password: string) =>
  api.post<User>('/administration/users', { name, role, password })

/** Gives a user another role, or lets them sign in or not, which ends the sessions they have. */
export const changeUser = (name: string, role: UserRole, isEnabled: boolean) =>
  api.put<User>(`/administration/users/${encodeURIComponent(name)}`, { role, isEnabled })

/** Gives a user another password to sign in with once, which ends the sessions they have. */
export const setUserPassword = (name: string, password: string) =>
  api.put<User>(`/administration/users/${encodeURIComponent(name)}/password`, { password })

export const removeUser = (name: string) => api.delete<void>(`/administration/users/${encodeURIComponent(name)}`)
