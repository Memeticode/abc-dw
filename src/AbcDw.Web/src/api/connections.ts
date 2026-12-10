import { api } from './client'
import type { Preview } from './preview'

// The connection endpoints of the API, with the shapes they take and return. A password is
// sent with a request and is part of no answer.

/** The kinds of server a connection can go to. */
export type ConnectionKind = 'Postgres'

/** What each kind is called on the page. */
export const kindLabels: Record<ConnectionKind, string> = {
  Postgres: 'PostgreSQL server',
}

/** What a server of each kind runs, as it is written before the server's version. */
export const productNames: Record<ConnectionKind, string> = {
  Postgres: 'PostgreSQL',
}

/** The port a server of each kind listens on unless it was set up otherwise. */
export const defaultPorts: Record<ConnectionKind, number> = {
  Postgres: 5432,
}

/**
 * Whether this deployment's database can do something with connections of a kind:
 * `Available` when it can, `CanBeEnabled` when something is missing that the Administration
 * page can install, and `NotAvailable` when nothing AbcDw may do changes that.
 */
export type Availability = 'Available' | 'CanBeEnabled' | 'NotAvailable'

export interface ConnectionKindState {
  kind: ConnectionKind
  /** Whether connections of the kind can be made. */
  availability: Availability
  /** Why connections of the kind cannot be made as things are. Null when they can. */
  reason: string | null
  /**
   * Whether the constraints and indexes of the tables such a connection reaches can be read.
   * That can need more of the database than a connection does: connections are made, and
   * rows read through them, while it is missing.
   */
  definitions: Availability
  /** Why they cannot be read as things are. Null when they can. */
  definitionsReason: string | null
}

/** A connection as it was recorded: where it goes and the login it signs in with. */
export interface Connection {
  id: string
  kind: ConnectionKind
  server: string
  port: number
  /** The database on the server that the connection itself goes to. */
  database: string
  login: string
}

/** Where a connection is to go, with the password of its login. */
export interface ConnectionSettings {
  kind: ConnectionKind
  server: string
  port: number
  database: string
  login: string
  password: string
}

/** Where a connection is to go from now on. A password that is left out is kept as the database has it. */
export interface ConnectionChange {
  server: string
  port: number
  database: string
  login: string
  password?: string
}

/** What reaching the server found. */
export interface ConnectionTest {
  reached: boolean
  /** The server's version in its own words, or null when it was not reached. */
  version: string | null
  /** The databases on the server that take connections, in order. Empty when it was not reached. */
  databases: string[]
  /** Why the server was not reached, or null when it was. */
  error: string | null
}

/** What a connection looks like at the moment it was asked. */
export interface ConnectionState extends ConnectionTest {
  /** What no longer agrees between the connection as it was recorded and the database, in words. */
  problems: string[]
}

/**
 * The keys under which answers are cached. Everything about one connection is under
 * ['connections', id]. The kinds are kept apart, because they are about the database and
 * not about any one connection.
 */
export const connectionKeys = {
  all: ['connections'] as const,
  connection: (id: string) => ['connections', id] as const,
  definition: (id: string) => ['connections', id, 'definition'] as const,
  state: (id: string) => ['connections', id, 'state'] as const,
  kinds: ['connection-kinds'] as const,
}

const pathOf = (id: string) => `/connections/${encodeURIComponent(id)}`

export const getConnectionKinds = () => api.get<ConnectionKindState[]>('/administration/database/connection-kinds')

export const previewEnableConnectionKind = (kind: ConnectionKind) =>
  api.post<Preview>(`/administration/database/connection-kinds/${kind}/enable?preview=true`)

/** Installs in the database what connections of the kind need, and answers with the kinds as they are afterwards. */
export const enableConnectionKind = (kind: ConnectionKind) =>
  api.post<ConnectionKindState[]>(`/administration/database/connection-kinds/${kind}/enable`)

export const listConnections = () => api.get<Connection[]>('/connections')

export const getConnection = (id: string) => api.get<Connection>(pathOf(id))

export const getConnectionState = (id: string) => api.get<ConnectionState>(`${pathOf(id)}/state`)

/** Tries where a connection would go, without making it. Nothing is kept. */
export const testConnection = (settings: ConnectionSettings) =>
  api.post<ConnectionTest>('/connections?test=true', settings)

export const previewCreateConnection = (id: string, settings: ConnectionSettings) =>
  api.post<Preview>('/connections?preview=true', { id, ...settings })

export const createConnection = (id: string, settings: ConnectionSettings) =>
  api.post<Connection>('/connections', { id, ...settings })

export const previewChangeConnection = (id: string, change: ConnectionChange) =>
  api.put<Preview>(`${pathOf(id)}?preview=true`, change)

export const changeConnection = (id: string, change: ConnectionChange) => api.put<Connection>(pathOf(id), change)

export const previewDropConnection = (id: string) => api.delete<Preview>(`${pathOf(id)}?preview=true`)

export const dropConnection = (id: string) => api.delete<void>(pathOf(id))
