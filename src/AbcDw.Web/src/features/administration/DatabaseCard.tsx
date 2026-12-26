import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Fragment, useState } from 'react'
import {
  administrationKeys,
  enableSnapshotReads,
  getDatabaseState,
  previewEnableSnapshotReads,
  previewSetUp,
  setUp,
  type Database,
  type DatabaseState,
  type Schema,
  type SchemaGroup,
} from '../../api/administration'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { ErrorNote } from '../../components/Feedback'
import { PlusIcon } from '../../components/icons'

/** The groups of schemas in the order they are shown, and what each group is. */
const groups: { group: SchemaGroup; title: string; holds: string }[] = [
  { group: 'Warehouse', title: 'Warehouse schemas', holds: 'The data of the warehouse, and the views that shape it.' },
  { group: 'Catalog', title: 'Catalog schemas', holds: 'What describes the data: its business meaning, and where it comes from.' },
  { group: 'Deployment', title: 'Deployment schemas', holds: 'What the deployment itself is set to, which is about no data in particular.' },
]

/** How many there are of something, such as `1 schema` or `3 tables`. */
const countOf = (count: number, one: string, many: string) => `${count} ${count === 1 ? one : many}`

/** What the database lacks, such as `6 schemas, 3 tables and 3 roles`, or nothing when it lacks nothing. */
function describeMissing(state: DatabaseState): string {
  const parts = [
    state.missingSchemas.length > 0 ? countOf(state.missingSchemas.length, 'schema', 'schemas') : '',
    state.missingTables.length > 0 ? countOf(state.missingTables.length, 'table', 'tables') : '',
    state.missingRoles.length > 0 ? countOf(state.missingRoles.length, 'role', 'roles') : '',
  ].filter((part) => part !== '')
  return parts.length > 2 ? `${parts.slice(0, -1).join(', ')} and ${parts.at(-1)}` : parts.join(' and ')
}

/**
 * The deployment's database: where its settings point, whether it can be reached, and which of
 * AbcDw's schemas and tables it has. What the settings say is shown at once; what the database
 * answers is asked for separately, so the card is not empty while a database that cannot be
 * reached is waited for.
 *
 * This is the one place where AbcDw's own schemas and tables are created. Nothing creates them
 * on the way to something else.
 */
export function DatabaseCard({ database }: { database: Database }) {
  const queryClient = useQueryClient()
  const [settingUp, setSettingUp] = useState(false)
  const [turningSnapshotReadsOn, setTurningSnapshotReadsOn] = useState(false)
  const state = useQuery({ queryKey: administrationKeys.databaseState, queryFn: getDatabaseState })

  // What the database answered, or null while it has not, or when it could not be reached.
  const answer = state.data?.answers ? state.data : null
  const missing = answer ? describeMissing(answer) : ''
  const outdated = answer?.outdatedProcedures ?? []

  return (
    <div className="panel database-card">
      <header className="database-card-header">
        <h3>Database</h3>
        {state.isPending ? (
          <span className="badge">Checking…</span>
        ) : answer ? (
          <span className="badge ok">Connected</span>
        ) : (
          <span className="badge danger">Not reachable</span>
        )}
      </header>

      <dl className="values">
        <div>
          <dt>Setting</dt>
          <dd className="mono">ConnectionStrings:{database.name}</dd>
        </div>
        <div>
          <dt>Server</dt>
          <dd className="mono">{database.server ?? <span className="null">Not set</span>}</dd>
        </div>
        <div>
          <dt>Database</dt>
          <dd className="mono">
            {database.database ?? <span className="null">The login's default database</span>}
          </dd>
        </div>
        <div>
          <dt>Login</dt>
          <dd className="mono">{database.user ?? <span className="null">The account the host runs under</span>}</dd>
        </div>
        <div>
          <dt>Version</dt>
          <dd>
            {state.data?.version ? (
              `${database.engine} ${state.data.version}`
            ) : (
              <span className="null">{state.isPending ? 'Checking…' : 'Unknown'}</span>
            )}
          </dd>
        </div>
      </dl>

      {answer?.loginIsSuperuser && (
        <div className="note warning" role="alert">
          <p>
            <strong>
              AbcDw is signed in as <span className="mono">{answer.login}</span>, which is a superuser of the
              database server.
            </strong>
          </p>
          {database.roles.length > 0 ? (
            <p>
              The SQL of a transformation or a validation runs as the role{' '}
              <span className="mono">abcdw_engineer</span>, not as this login. Everything else AbcDw does it does
              as this login, which as a superuser is held to no rule of the database server. Give AbcDw a login of
              its own that is no superuser, and set the host's connection to it.
            </p>
          ) : (
            <p>
              The SQL of a transformation or a validation runs as this login, with everything the login may do. As
              a superuser that includes reading files on the database server and every database on it. Give AbcDw
              a login of its own that is no superuser, and set the host's connection to it.
            </p>
          )}
        </div>
      )}

      {state.isError && <ErrorNote error={state.error} onRetry={() => state.refetch()} />}
      {state.data && !state.data.answers && (
        <div className="note error" role="alert">
          <p>AbcDw cannot reach this database. {state.data.error}</p>
          <button type="button" className="button small" onClick={() => state.refetch()}>
            Try again
          </button>
        </div>
      )}

      <div className="schema-groups">
        {groups.map(({ group, title, holds }) => (
          <section key={group} aria-label={title}>
            <h4>{title}</h4>
            <p className="muted">{holds}</p>
            <ul className="schemas">
              {database.schemas
                .filter((schema) => schema.group === group)
                .map((schema) => (
                  <SchemaRow key={schema.name} schema={schema} answer={answer} isChecking={state.isPending} />
                ))}
            </ul>
          </section>
        ))}
      </div>

      {database.roles.length > 0 && (
        <section className="schema-groups" aria-label="Roles">
          <h4>Roles</h4>
          <p className="muted">
            What a consumer, an engineer, and an administrator may do in the database. Nobody signs in as one: a
            role is given to a login. The SQL that users write runs as the engineer's, whatever the login AbcDw
            connects with may do, and the login of a person or a tool that queries the warehouse is given the
            consumer's.
          </p>
          <ul className="schemas">
            {database.roles.map((role) => (
              <li key={role.name}>
                <span className="mono">{role.name}</span>
                <span className="muted">{role.may}</span>
                {!answer ? (
                  <span className="badge">{state.isPending ? 'Checking…' : 'Unknown'}</span>
                ) : answer.missingRoles.includes(role.name) ? (
                  <span className="badge warn">Missing</span>
                ) : (
                  <span className="badge ok">Exists</span>
                )}
              </li>
            ))}
          </ul>
        </section>
      )}

      {(missing !== '' || outdated.length > 0) && (
        <div className="set-up">
          {missing !== '' && (
            <p>
              The database lacks {missing}. AbcDw creates nothing in a database on its own: a feature that
              needs what is missing says so until the database is set up here.
            </p>
          )}
          {outdated.length > 0 && (
            <p>
              {countOf(outdated.length, 'procedure', 'procedures')} of the transformations{' '}
              {outdated.length === 1 ? 'is' : 'are'} not what this version of AbcDw generates:{' '}
              <span className="mono">
                {outdated
                  .slice(0, 5)
                  .map((procedure) => `${procedure.schema}.${procedure.name}`)
                  .join(', ')}
              </span>
              {outdated.length > 5 && ` and ${outdated.length - 5} more`}. A transformation whose procedure is
              not the generated one is not refreshed. Setting up the database makes {outdated.length === 1 ? 'it' : 'them'}{' '}
              again, and changes no table.
            </p>
          )}
          <button type="button" className="button primary for-administrator" onClick={() => setSettingUp(true)}>
            <PlusIcon />
            Set up the database
          </button>
        </div>
      )}

      {answer && !answer.snapshotReads && (
        <div className="set-up" role="region" aria-label="Consistent reads">
          <p>
            <strong>This database does not give a statement one view of the data.</strong> A statement that reads
            while a load changes the same rows can then see some rows as they were before the load and others as they
            are after it, so a count and the total it is a share of can be of two moments. Queries of the semantic
            layer are not answered until this is turned on.
          </p>
          <p>
            Turning it on changes a setting of the whole database, called{' '}
            <span className="mono">READ_COMMITTED_SNAPSHOT</span>. The database takes it only while nothing else is
            connected to it. AbcDw ends no connection for it: if something else is connected, nothing is changed,
            and you are told so.
          </p>
          <button
            type="button"
            className="button for-administrator"
            onClick={() => setTurningSnapshotReadsOn(true)}
          >
            Turn on consistent reads
          </button>
        </div>
      )}

      {turningSnapshotReadsOn && (
        <ConfirmChangeDialog
          title="Turn on consistent reads"
          confirmLabel="Turn on consistent reads"
          preview={previewEnableSnapshotReads}
          apply={enableSnapshotReads}
          onClose={() => setTurningSnapshotReadsOn(false)}
          onDone={() => {
            setTurningSnapshotReadsOn(false)
            void queryClient.invalidateQueries()
          }}
        >
          <p>
            Each statement will see the data as it was at the moment the statement began, and reading will no longer
            wait for a load to end, nor a load for reading. The server keeps the rows as they were for as long as a
            statement still reads them. No table is changed. The setting stays until an administrator of the server
            turns it off.
          </p>
        </ConfirmChangeDialog>
      )}

      {settingUp && (
        <ConfirmChangeDialog
          title="Set up the database"
          confirmLabel="Set up the database"
          preview={previewSetUp}
          apply={setUp}
          onClose={() => setSettingUp(false)}
          onDone={() => {
            setSettingUp(false)
            // What was refused for want of a schema or a table may be answered now.
            void queryClient.invalidateQueries()
          }}
        >
          <p>
            Each schema that is missing is created empty, and each table of AbcDw's own that is missing is
            created empty in its schema. Each role that is missing is made and given what it is to have, and what
            holds SQL that users wrote is made the engineer's. A procedure of a transformation that is not the one
            this version of AbcDw generates is made again. Every table the database already has is left as it is.
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}

interface SchemaRowProps {
  schema: Schema
  /** What the database answered, or null when it has not answered. */
  answer: DatabaseState | null
  isChecking: boolean
}

/** One schema: its name, what it holds, the tables of AbcDw's own in it, and whether all of that is there. */
function SchemaRow({ schema, answer, isChecking }: SchemaRowProps) {
  const isMissing = answer?.missingSchemas.includes(schema.name) === true
  const missingTables = (answer?.missingTables ?? [])
    .filter((table) => table.schema === schema.name)
    .map((table) => table.name)

  return (
    <li>
      <span className="mono">{schema.name}</span>
      <span className="muted">
        {schema.holds}
        {schema.tables.length > 0 && (
          <span className="schema-tables">
            Tables of AbcDw's own:{' '}
            {schema.tables.map((table, index) => (
              <Fragment key={table}>
                {index > 0 && ', '}
                <span className="mono">{table}</span>
                {/* A missing schema says it all: only a table missing from a schema that is there is pointed out. */}
                {!isMissing && missingTables.includes(table) && <strong> (missing)</strong>}
              </Fragment>
            ))}
          </span>
        )}
      </span>
      {!answer ? (
        <span className="badge">{isChecking ? 'Checking…' : 'Unknown'}</span>
      ) : isMissing ? (
        <span className="badge warn">Missing</span>
      ) : missingTables.length > 0 ? (
        <span className="badge warn">Incomplete</span>
      ) : (
        <span className="badge ok">Exists</span>
      )}
    </li>
  )
}
