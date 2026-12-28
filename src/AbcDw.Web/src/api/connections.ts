import { api } from './client'
import type { Preview } from './preview'

// The connection endpoints of the API, with the shapes they take and return. A password is
// sent with a request and is part of no answer.

/** The kinds of server a connection can go to. */
export type ConnectionKind = 'Postgres' | 'SqlServer'

/** What each kind is called on the page. */
export const kindLabels: Record<ConnectionKind, string> = {
  Postgres: 'PostgreSQL server',
  SqlServer: 'SQL Server',
}

/** What a server of each kind runs, as it is written before the server's version. */
export const productNames: Record<ConnectionKind, string> = {
  Postgres: 'PostgreSQL',
  SqlServer: 'SQL Server',
}

/** The port a server of each kind listens on unless it was set up otherwise. */
export const defaultPorts: Record<ConnectionKind, number> = {
  Postgres: 5432,
  SqlServer: 1433,
}

/** A database that is there on most servers of each kind, to connect through. */
export const defaultDatabases: Record<ConnectionKind, string> = {
  Postgres: 'postgres',
  SqlServer: 'master',
}

/**
 * Whether this deployment's database can do something with connections of a kind:
 * `Available` when it can, `CanBeEnabled` when something is missing that can be installed
 * where connections are managed, and `NotAvailable` when nothing AbcDw may do changes that.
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
  /** The ways a connection of the kind can be encrypted here, the least guarded first. */
  encryptions: Exclude<ConnectionEncryption, 'Other'>[]
  /** Why the encryption cannot be chosen freely here, and what decides it instead. Null when it can. */
  encryptionNote: string | null
}

/**
 * How what passes between the database and the server is protected on its way, the password
 * included: `Prefer`, encrypted when the server offers it, `Require`, always encrypted, or
 * `VerifyFull`, always encrypted and with the server's certificate checked. `Other` is what a
 * connection has that was given something else by other means; none is made or changed to it.
 */
export type ConnectionEncryption = 'Prefer' | 'Require' | 'VerifyFull' | 'Other'

/** The ways a connection can be encrypted, in the order they are offered: the least guarded first. */
export const encryptions: Exclude<ConnectionEncryption, 'Other'>[] = ['Prefer', 'Require', 'VerifyFull']

/** What each way of encrypting is called on the page. */
export const encryptionLabels: Record<ConnectionEncryption, string> = {
  Prefer: 'When the server offers it',
  Require: 'Always',
  VerifyFull: "Always, and check the server's certificate",
  Other: 'Set by other means',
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
  encryption: ConnectionEncryption
  /**
   * The name of the secret the connection signs in with, or null for one whose password was
   * typed. Never the password, which no answer holds.
   */
  passwordSecret: string | null
}

/**
 * How a connection signs in: with a password that is typed, or with a secret of the
 * deployment that is named, and never with both.
 */
export type ConnectionPassword = { password: string } | { passwordSecret: string }

/** Where a connection is to go, and how its login signs in. */
export type ConnectionSettings = {
  kind: ConnectionKind
  server: string
  port: number
  database: string
  login: string
  encryption: ConnectionEncryption
} & ConnectionPassword

/**
 * Where a connection is to go from now on. With neither a password nor a secret, it signs in
 * as it did: the database keeps the password it has.
 */
export interface ConnectionChange {
  server: string
  port: number
  database: string
  login: string
  encryption: ConnectionEncryption
  password?: string
  passwordSecret?: string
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

export const previewApplyConnectionSecret = (id: string) =>
  api.post<Preview>(`${pathOf(id)}/apply-secret?preview=true`)

/**
 * Hands the database the value the connection's secret has now. For a secret the deployment
 * is given from outside, which AbcDw does not see change.
 */
export const applyConnectionSecret = (id: string) => api.post<Connection>(`${pathOf(id)}/apply-secret`)

export const previewDropConnection = (id: string) => api.delete<Preview>(`${pathOf(id)}?preview=true`)

export const dropConnection = (id: string) => api.delete<void>(pathOf(id))
