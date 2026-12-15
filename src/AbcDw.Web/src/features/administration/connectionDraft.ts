import { defaultPorts, type Connection, type ConnectionKind } from '../../api/connections'

// Where a connection goes, as it is typed into a form, and what a form sends for it.

/** Where a connection goes, as it is typed into a form. */
export interface ConnectionDraft {
  server: string
  /** Digits, or nothing. */
  port: string
  database: string
  login: string
  /** The password as it was typed. It is kept only while the form is open. */
  password: string
}

/** A connection of a kind that has had nothing typed for it yet, with what such a server usually has. */
export const emptyDraft = (kind: ConnectionKind): ConnectionDraft => ({
  server: '',
  port: String(defaultPorts[kind]),
  database: 'postgres',
  login: '',
  password: '',
})

/** Where a connection goes now, as it is shown in a form for changing it. Its password is not known here. */
export const draftOf = (connection: Connection): ConnectionDraft => ({
  server: connection.server,
  port: String(connection.port),
  database: connection.database,
  login: connection.login,
  password: '',
})

/** Whether what was typed for a port is one. The server decides; this keeps a form from sending what it would refuse. */
const isPort = (text: string) => /^\d{1,5}$/.test(text) && Number(text) >= 1 && Number(text) <= 65535

/** Whether everything but the password has been typed. */
export const hasWhereItGoes = (draft: ConnectionDraft) =>
  draft.server.trim() !== '' && isPort(draft.port) && draft.database.trim() !== '' && draft.login.trim() !== ''

/**
 * What a form sends for where a connection goes. A name is sent without the spaces around
 * it. The password is not part of this: it is sent exactly as it was typed.
 */
export const whereItGoes = (draft: ConnectionDraft) => ({
  server: draft.server.trim(),
  port: Number(draft.port),
  database: draft.database.trim(),
  login: draft.login.trim(),
})
