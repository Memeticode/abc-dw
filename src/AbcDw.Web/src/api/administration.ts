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
  /** The roles AbcDw keeps in the database, the least first. Empty on an engine where SQL is not run as a role. */
  roles: DatabaseRole[]
}

/** A role AbcDw keeps in the database, which nobody signs in as, and what it may do. */
export interface DatabaseRole {
  name: string
  may: string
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
  /** The login AbcDw is signed in as, as the database knows it, or null when the database did not answer. */
  login: string | null
  /**
   * Whether that login is one the server holds to no rule: a superuser. SQL that users write
   * runs as the login, so it is to be false.
   */
  loginIsSuperuser: boolean
  /** The names of the roles the database lacks, or has given nothing here. */
  missingRoles: string[]
  /**
   * The procedures of the transformations that are not the ones this version of AbcDw generates:
   * made by a version that wrote them differently, changed by hand, or missing. Setting the
   * database up makes them again.
   */
  outdatedProcedures: { schema: string; name: string }[]
  /**
   * Whether each statement sees the data as it was at one moment, whatever is changed while it
   * runs. A query of the semantic layer is answered only where it is so. False also when the
   * database did not answer.
   */
  snapshotReads: boolean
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

/**
 * What is known of a secret of the deployment besides the secret itself, which no answer
 * holds: a password, a key, or whatever else lets AbcDw into another system.
 */
export interface Secret {
  name: string
  /** `Kept`: by AbcDw, encrypted, in the database. `Provided`: given to the deployment from outside, as a file or a variable. */
  origin: 'Kept' | 'Provided'
  /** What it is for, as whoever kept it said. */
  description: string | null
  /** When it was given its value. Null for one that is provided, which AbcDw does not see change. */
  changedAt: string | null
  changedBy: string | null
  /** Whether it is encrypted with the key the deployment encrypts with now. Null for one that is provided. */
  isUnderCurrentKey: boolean | null
  /** The IDs of the connections that sign in with it. */
  usedBy: string[]
  /** The IDs of the sign-in methods that are let into their provider with it. */
  usedBySignInMethods: string[]
  /** Whether it holds the key a provider of the agent lets the deployment in with, as the agent's settings say. */
  usedByAgent: boolean
}

/** The deployment's secrets, and whether it can keep any. */
export interface Secrets {
  /** Whether the deployment has a key to encrypt secrets with. Without one it keeps none. */
  canKeep: boolean
  /** What tells the key from another, which says nothing of the key. Null when there is none. */
  keyId: string | null
  /** The folder the deployment is given secrets in as files, or null when it has none. */
  providedDirectory: string | null
  secrets: Secret[]
}

/** The longest name a secret can have. */
export const maxSecretNameLength = 60

/** The longest secret that is kept, in characters. */
export const maxSecretLength = 8000

/** A provider that can answer for the agent, by its name. */
export type AgentProviderKind = 'Claude' | 'OpenAI'

/** The longest name of a model. */
export const maxAgentModelLength = 100

/** The most models a deployment allows of one provider. */
export const maxAgentModels = 50

/** The most a deployment can let one answer use its tools in a row. */
export const mostAgentRounds = 1000

/** A provider the deployment allows for its agent: the secret that holds its key, and the models of it that may answer. */
export interface AgentProviderSetup {
  kind: AgentProviderKind
  /** The name of the secret that holds the key the provider lets the deployment in with, or null when none is named yet. */
  secret: string | null
  /** The models that may answer, each as its provider writes it, such as `claude-opus-5-5`, in the order they are shown. */
  models: string[]
}

/** A model of a provider. */
export interface AgentModelChoice {
  provider: AgentProviderKind
  /** The model, as its provider writes it. */
  model: string
}

/**
 * Whether the deployment offers its users an agent, and who may answer for it. No key is
 * part of it: the settings name the secrets that hold the keys.
 */
export interface AgentSettings {
  /** Whether the agent is offered to the users. A deployment can keep the rest and not offer it. */
  isEnabled: boolean
  /** The providers the deployment allows, each once. */
  providers: AgentProviderSetup[]
  /** The model that answers where no other was chosen, which is one of those allowed, or null when none is said. */
  default: AgentModelChoice | null
  /** How often one answer may use its tools in a row, from 1 to `mostAgentRounds`. */
  maxRounds: number
  /** Whether a user may set a chat to auto mode, in which the agent makes changes without putting each to them first. */
  allowsAuto: boolean
}

/** A provider the host can ask, with a model to allow where none is allowed yet. */
export interface AgentProvider {
  kind: AgentProviderKind
  suggestedModel: string
}

/** The settings of the agent, with who gave it them and when, and the providers the host can ask. */
export interface Agent extends AgentSettings {
  /** When they were last changed, or null when the deployment was never given any. */
  changedAt: string | null
  changedBy: string | null
  available: AgentProvider[]
}

/** What a provider is tried with: the model that is to answer, and the secret that holds the key. */
export interface AgentTrialRequest {
  provider: AgentProviderKind
  model: string
  secret: string
}

/** What a provider answered when it was asked once. */
export interface AgentTrial {
  /** What it wrote, or null when it wrote nothing. */
  text: string | null
  /** Why the answer ended where it did. A trial calls no tools. */
  end: 'Finished' | 'CallsTools' | 'CutOff' | 'Declined'
  /** What the provider said of why it declined. */
  explanation: string | null
  /** The model that answered, as the provider names it. */
  model: string
  inputTokens: number | null
  outputTokens: number | null
}

/** The keys under which answers are cached. What the settings say is kept apart from what the database answers. */
export const administrationKeys = {
  database: ['administration', 'database'] as const,
  databaseState: ['administration', 'database', 'state'] as const,
  shapes: ['administration', 'database', 'shapes'] as const,
  environment: ['administration', 'environment'] as const,
  environmentVariables: ['administration', 'environment-variables'] as const,
  environmentVariableChanges: ['administration', 'environment-variables', 'changes'] as const,
  secrets: ['administration', 'secrets'] as const,
  agent: ['administration', 'agent'] as const,
}

/** The kinds of value an environment variable can hold. */
export const environmentVariableKinds = ['Text', 'Integer', 'Decimal', 'Date', 'Boolean'] as const

export type EnvironmentVariableKind = (typeof environmentVariableKinds)[number]

/** The longest name an environment variable can have. */
export const maxEnvironmentVariableNameLength = 60

/** The most characters the value of an environment variable can have. */
export const maxEnvironmentVariableValueLength = 2000

/** What is said of an environment variable when it is set: all of it but its name. */
export interface EnvironmentVariableSettings {
  kind: EnvironmentVariableKind
  /** The value, as a value of the kind is written: a date as 2026-07-01, a number with a point before its decimals, true or false. */
  value: string
  /** What the variable is for, or null for none. */
  description: string | null
}

/**
 * A named value of this deployment, which differs from one deployment to the next, such as how
 * many days of orders are kept. It is no secret: every value it had is kept and shown.
 */
export interface EnvironmentVariable extends EnvironmentVariableSettings {
  name: string
  /** How many times it has been changed, counting when it was made. */
  revision: number
  changedAt: string
  changedBy: string | null
  /**
   * What names it, with the tag {env:name}: transformations and their validations in their SQL, and data
   * sources of files in a directory. While there is one, the variable is not removed, and while SQL names
   * it, it keeps its kind.
   */
  usedBy: EnvironmentVariableUse[]
}

/** Something that names an environment variable: the SQL of a transformation or a validation, or a directory of a source of files. */
export interface EnvironmentVariableUse {
  /** The transformation, or the one the validation is of. Null when a data source names the variable. */
  transformationId: string | null
  /** The number of the validation, or null when it is the SQL of the transformation itself. */
  validationNumber: number | null
  /** The data source of files whose directory or folder names the variable, or null when SQL does. */
  dataSourceId: string | null
}

/** One change to an environment variable: what it was given, or that it was removed. */
export interface EnvironmentVariableChange {
  name: string
  revision: number
  /** Whether the change removed the variable. Its kind, value, and description are then null. */
  isRemoved: boolean
  kind: EnvironmentVariableKind | null
  value: string | null
  description: string | null
  changedAt: string
  changedBy: string | null
  /** Why the change was made, when that was said. */
  comment: string | null
}

const variablePath = (name: string) => `/administration/environment/variables/${encodeURIComponent(name)}`

/** The environment variables there are, in order of their names. */
export const listEnvironmentVariables = () => api.get<EnvironmentVariable[]>('/administration/environment/variables')

/** Every change to every environment variable, the latest first. */
export const getEnvironmentVariableChanges = () =>
  api.get<EnvironmentVariableChange[]>('/administration/environment/variables/changes')

/** What setting an environment variable would do. */
export const previewSetEnvironmentVariable = (name: string, settings: EnvironmentVariableSettings) =>
  api.put<Preview>(`${variablePath(name)}?preview=true`, settings)

/** Sets an environment variable: makes one of that name, or gives the one there is what is said. */
export const setEnvironmentVariable = (name: string, settings: EnvironmentVariableSettings, why = '') =>
  api.put<EnvironmentVariable>(variablePath(name), { ...settings, comment: why.trim() === '' ? undefined : why })

/** What removing an environment variable would do. */
export const previewRemoveEnvironmentVariable = (name: string) => api.delete<Preview>(`${variablePath(name)}?preview=true`)

/** Removes an environment variable. What it was stays among the changes. */
export const removeEnvironmentVariable = (name: string, why = '') =>
  api.delete<void>(`${variablePath(name)}${why.trim() === '' ? '' : `?comment=${encodeURIComponent(why)}`}`)

const secretPath = (name: string) => `/administration/secrets/${encodeURIComponent(name)}`

export const getSecrets = () => api.get<Secrets>('/administration/secrets')

export const previewKeepSecret = (name: string, value: string, description: string | null) =>
  api.put<Preview>(`${secretPath(name)}?preview=true`, { value, description })

/**
 * Keeps a secret under a name, encrypted, in place of the one kept under it, and hands the
 * new value to the connections that sign in with it. The value is in no answer.
 */
export const keepSecret = (name: string, value: string, description: string | null, why = '') =>
  api.put<Secret>(secretPath(name), { value, description, comment: why.trim() === '' ? undefined : why })

export const previewForgetSecret = (name: string) => api.delete<Preview>(`${secretPath(name)}?preview=true`)

export const forgetSecret = (name: string) => api.delete<void>(secretPath(name))

/** Encrypts with the current key every secret that an earlier key encrypted, and answers with how many there were. */
export const sealSecretsAgain = () => api.post<{ sealedAgain: number }>('/administration/secrets/seal-again')

export const getEnvironment = () => api.get<Environment>('/administration/environment')

/**
 * Gives the deployment another name, tag, and colour, all of them at once: what is null is
 * taken away. Answers with the environment as it is afterwards.
 */
export const setEnvironment = (environment: EnvironmentSettings) =>
  api.put<Environment>('/administration/environment', environment)

export const getAgent = () => api.get<Agent>('/administration/agent')

export const previewSetAgent = (settings: AgentSettings) =>
  api.put<Preview>('/administration/agent?preview=true', settings)

/**
 * Gives the agent other settings, all of them at once: what is left out is taken away.
 * Answers with the settings as they are afterwards.
 */
export const setAgent = (settings: AgentSettings, why = '') =>
  api.put<Agent>('/administration/agent', { ...settings, comment: why.trim() === '' ? undefined : why })

/**
 * Asks a provider once, with settings as they are typed, which need not be the ones that are
 * kept. The provider gives a real answer, which the account of the key is charged for.
 */
export const tryAgent = ({ provider, model, secret }: AgentTrialRequest) =>
  api.post<AgentTrial>('/administration/agent/try', { provider, model, secret })

export const getDatabase = () => api.get<Database>('/administration/database')

export const getDatabaseState = () => api.get<DatabaseState>('/administration/database/state')

export const previewSetUp = () => api.post<Preview>('/administration/database/setup?preview=true')

/** Creates the schemas and tables the database lacks, and answers with the database as it is afterwards. */
export const setUp = () => api.post<DatabaseState>('/administration/database/setup')

/** Asks what making the database give each statement one view of the data would do, without doing it. */
export const previewEnableSnapshotReads = () =>
  api.post<Preview>('/administration/database/snapshot-reads/enable?preview=true')

/**
 * Makes the database give each statement one view of the data, and answers with the database as
 * it is afterwards. It is refused while something else is connected to the database.
 */
export const enableSnapshotReads = () => api.post<DatabaseState>('/administration/database/snapshot-reads/enable')

/** Whether the database can hold shapes, columns of the kinds Geography and Geometry. */
export interface ShapeSupport {
  /**
   * `Available` when it can, `CanBeEnabled` when something is missing that the Administration
   * page can install, and `NotAvailable` when nothing AbcDw may do changes that.
   */
  availability: 'Available' | 'CanBeEnabled' | 'NotAvailable'
  /** Why it cannot as things are, with the statement that changes it where there is one. Null when it can. */
  reason: string | null
}

export const getShapeSupport = () => api.get<ShapeSupport>('/administration/database/shapes')

export const previewEnableShapes = () => api.post<Preview>('/administration/database/shapes/enable?preview=true')

/** Installs what holding shapes needs, and answers with whether the database holds them afterwards. */
export const enableShapes = () => api.post<ShapeSupport>('/administration/database/shapes/enable')
