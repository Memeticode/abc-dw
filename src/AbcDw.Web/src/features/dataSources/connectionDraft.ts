import {
  defaultDatabases,
  defaultPorts,
  type Connection,
  type ConnectionEncryption,
  type ConnectionKind,
  type ConnectionPassword,
} from '../../api/connections'

// Where a connection goes, as it is typed into a form, and what a form sends for it.

/** Where a connection goes, as it is typed into a form. */
export interface ConnectionDraft {
  server: string
  /** Digits, or nothing. */
  port: string
  database: string
  login: string
  encryption: ConnectionEncryption
  /** The password as it was typed. It is kept only while the form is open. */
  password: string
  /**
   * The secret the connection is to sign in with, in place of a typed password: its name,
   * nothing while none has been picked yet, or null when the password is typed.
   */
  secret: string | null
}

/** A connection of a kind that has had nothing typed for it yet, with what such a server usually has. */
export const emptyDraft = (kind: ConnectionKind): ConnectionDraft => ({
  server: '',
  port: String(defaultPorts[kind]),
  database: defaultDatabases[kind],
  login: '',
  // A new connection is encrypted unless whoever makes it says otherwise.
  encryption: 'Require',
  password: '',
  secret: null,
})

/** Where a connection goes now, as it is shown in a form for changing it. Its password is not known here. */
export const draftOf = (connection: Connection): ConnectionDraft => ({
  server: connection.server,
  port: String(connection.port),
  database: connection.database,
  login: connection.login,
  encryption: connection.encryption,
  password: '',
  secret: connection.passwordSecret,
})

/** Whether what was typed for a port is one. The server decides; this keeps a form from sending what it would refuse. */
const isPort = (text: string) => /^\d{1,5}$/.test(text) && Number(text) >= 1 && Number(text) <= 65535

/**
 * Whether everything but the password has been typed, and how the connection is encrypted is
 * one of the ways to choose from, which it is not for one that was given another by other means.
 */
export const hasWhereItGoes = (draft: ConnectionDraft) =>
  draft.server.trim() !== '' &&
  isPort(draft.port) &&
  draft.database.trim() !== '' &&
  draft.login.trim() !== '' &&
  draft.encryption !== 'Other'

/** Whether the form says how the connection signs in: a password was typed, or a secret was picked. */
export const hasPassword = (draft: ConnectionDraft) => (draft.secret === null ? draft.password !== '' : draft.secret !== '')

/**
 * What a form sends for how a connection signs in: the secret that was picked, by its name,
 * or the password exactly as it was typed.
 */
export const passwordOf = (draft: ConnectionDraft): ConnectionPassword =>
  draft.secret === null ? { password: draft.password } : { passwordSecret: draft.secret }

/**
 * What a form sends for where a connection goes. A name is sent without the spaces around
 * it. The password is not part of this: it is sent exactly as it was typed.
 */
export const whereItGoes = (draft: ConnectionDraft) => ({
  server: draft.server.trim(),
  port: Number(draft.port),
  database: draft.database.trim(),
  login: draft.login.trim(),
  encryption: draft.encryption,
})
