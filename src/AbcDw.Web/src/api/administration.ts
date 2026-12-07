import { api } from './client'
import type { Preview } from './preview'

// The administration endpoints of the API, with the shapes they return.

/** The two groups the schemas of the database fall into. */
export type SchemaGroup = 'Warehouse' | 'Catalog'

/** A schema AbcDw keeps in the database, the group it belongs to, and what it holds. */
export interface Schema {
  name: string
  group: SchemaGroup
  holds: string
}

/** The deployment's database as the host's settings describe it. Reading it does not ask the database. */
export interface Database {
  /** The engine the database is on, such as PostgreSQL. */
  engine: string
  /** The name of the database's connection string in the host's settings: AbcDw. */
  name: string
  /** The server the settings name, or null when they name none. */
  server: string | null
  /** The database on that server, or null when the settings leave the choice to the server. */
  database: string | null
  /** The login the settings name, or null when they name none. A password is never part of this. */
  user: string | null
  schemas: Schema[]
}

/** What the database looks like at the moment it was asked. */
export interface DatabaseState {
  answers: boolean
  /** The server's version in its own words, or null when the database did not answer. */
  version: string | null
  /** Why the database could not be read, or null when it answered. */
  error: string | null
  /** The names of the schemas the database lacks. Empty when it did not answer, because nothing is known then. */
  missingSchemas: string[]
}

/** The keys under which answers are cached. What the settings say is kept apart from what the database answers. */
export const administrationKeys = {
  database: ['administration', 'database'] as const,
  databaseState: ['administration', 'database', 'state'] as const,
}

export const getDatabase = () => api.get<Database>('/administration/database')

export const getDatabaseState = () => api.get<DatabaseState>('/administration/database/state')

export const previewCreateSchemas = () => api.post<Preview>('/administration/database/schemas?preview=true')

/** Creates the schemas the database lacks, and answers with the database as it is afterwards. */
export const createSchemas = () => api.post<DatabaseState>('/administration/database/schemas')
