import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import {
  administrationKeys,
  createSchemas,
  getDatabaseState,
  previewCreateSchemas,
  type Database,
  type SchemaGroup,
} from '../../api/administration'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { ErrorNote } from '../../components/Feedback'
import { PlusIcon } from '../../components/icons'

/** The groups of schemas in the order they are shown, and what each group is. */
const groups: { group: SchemaGroup; title: string; holds: string }[] = [
  { group: 'Warehouse', title: 'Warehouse schemas', holds: 'The data of the warehouse, and the views that shape it.' },
  { group: 'Catalog', title: 'Catalog schemas', holds: 'What describes the data: its business meaning, and where it comes from.' },
]

/**
 * The deployment's database: where its settings point, whether it can be reached, and which of
 * AbcDw's schemas it has. What the settings say is shown at once; what the database answers is
 * asked for separately, so the card is not empty while a database that cannot be reached is waited for.
 */
export function DatabaseCard({ database }: { database: Database }) {
  const queryClient = useQueryClient()
  const [creating, setCreating] = useState(false)
  const state = useQuery({ queryKey: administrationKeys.databaseState, queryFn: getDatabaseState })

  const reached = state.data?.answers === true
  const missing = state.data?.answers ? state.data.missingSchemas : []

  return (
    <div className="panel database-card">
      <header className="database-card-header">
        <h3>Database</h3>
        {state.isPending ? (
          <span className="badge">Checking…</span>
        ) : reached ? (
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
                  <li key={schema.name}>
                    <span className="mono">{schema.name}</span>
                    <span className="muted">{schema.holds}</span>
                    {!reached ? (
                      <span className="badge">{state.isPending ? 'Checking…' : 'Unknown'}</span>
                    ) : missing.includes(schema.name) ? (
                      <span className="badge warn">Missing</span>
                    ) : (
                      <span className="badge ok">Exists</span>
                    )}
                  </li>
                ))}
            </ul>
          </section>
        ))}
      </div>

      {missing.length > 0 && (
        <div>
          <button type="button" className="button primary" onClick={() => setCreating(true)}>
            <PlusIcon />
            {missing.length === 1 ? 'Create the missing schema' : `Create the ${missing.length} missing schemas`}
          </button>
        </div>
      )}

      {creating && (
        <ConfirmChangeDialog
          title={missing.length === 1 ? 'Create the missing schema' : 'Create the missing schemas'}
          confirmLabel={missing.length === 1 ? 'Create schema' : 'Create schemas'}
          preview={previewCreateSchemas}
          apply={createSchemas}
          onClose={() => setCreating(false)}
          onDone={() => {
            setCreating(false)
            void queryClient.invalidateQueries({ queryKey: administrationKeys.databaseState })
          }}
        >
          <p>Each schema is created empty. The schemas the database already has are left as they are.</p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}
