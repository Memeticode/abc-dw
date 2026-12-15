import { api } from './client'
import type { Preview } from './preview'

// The administration endpoints of the API, with the shapes they return.

/** The groups the schemas of the database fall into. */
export type SchemaGroup = 'Warehouse' | 'Catalog' | 'Deployment'

/** A schema AbcDw keeps in the database, the group it belongs to, and what it holds. */
export interface Schema {
  name: string
  group: SchemaGroup
  holds: string
  /** The names of the tables of its own that AbcDw keeps in the schema. A table a user defines is not one of them. */
  tables: string[]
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
  /** The tables of AbcDw's own that the database lacks. A table whose schema is missing is missing too. */
  missingTables: { schema: string; name: string }[]
}

/** The colours a deployment can be marked with, in the order they are offered. */
export const environmentColors = ['Red', 'Orange', 'Yellow', 'Green', 'Teal', 'Blue', 'Purple', 'Pink', 'Gray'] as const

/** A colour a deployment can be marked with, by its name. What shade it is shown in is for where it is shown to say. */
export type EnvironmentColor = (typeof environmentColors)[number]

/** The longest name a deployment can have. */
export const maxEnvironmentNameLength = 60

/** The longest environment tag a deployment can have. */
export const maxEnvironmentTagLength = 20

/**
 * What the deployment calls itself, which is shown where the application names itself: a
 * name in place of the application's, a tag for the environment it is, and a colour. Each is
 * optional.
 */
export interface EnvironmentSettings {
  name: string | null
  /** Which environment the deployment is, in a word, such as `dev` or `staging`. */
  tag: string | null
  color: EnvironmentColor | null
  /** Whether the tag is shown. A deployment can keep its tag and not show it. */
  showsTag: boolean
}

/** What the deployment calls itself, with who gave it that and when. */
export interface Environment extends EnvironmentSettings {
  /** When it was last changed, or null when it has never been given anything. */
  changedAt: string | null
  changedBy: string | null
}

/** The keys under which answers are cached. What the settings say is kept apart from what the database answers. */
export const administrationKeys = {
  database: ['administration', 'database'] as const,
  databaseState: ['administration', 'database', 'state'] as const,
  environment: ['administration', 'environment'] as const,
}

export const getEnvironment = () => api.get<Environment>('/administration/environment')

/**
 * Gives the deployment another name, tag, and colour, all of them at once: what is null is
 * taken away. Answers with the environment as it is afterwards.
 */
export const setEnvironment = (environment: EnvironmentSettings) =>
  api.put<Environment>('/administration/environment', environment)

export const getDatabase = () => api.get<Database>('/administration/database')

export const getDatabaseState = () => api.get<DatabaseState>('/administration/database/state')

export const previewSetUp = () => api.post<Preview>('/administration/database/setup?preview=true')

/** Creates the schemas and tables the database lacks, and answers with the database as it is afterwards. */
export const setUp = () => api.post<DatabaseState>('/administration/database/setup')
