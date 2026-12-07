import { useMutation } from '@tanstack/react-query'
import { useId } from 'react'
import { kindLabels, productNames, testConnection, type ConnectionKind } from '../../api/connections'
import { ErrorNote, Loading } from '../../components/Feedback'
import { hasWhereItGoes, whereItGoes, type ConnectionDraft } from './connectionDraft'

interface ConnectionFieldsProps {
  kind: ConnectionKind
  draft: ConnectionDraft
  onChange: (draft: ConnectionDraft) => void
  /** True for a connection that exists: it keeps its password unless a new one is typed. */
  keepsPassword?: boolean
}

/**
 * The fields for where a connection goes and the login it signs in with, and a way to try
 * them before anything is made. A try makes nothing: its result is about what the fields
 * say at that moment, and is cleared as soon as one of them changes.
 */
export function ConnectionFields({ kind, draft, onChange, keepsPassword = false }: ConnectionFieldsProps) {
  const fieldId = useId()

  // The password is no part of what the try is remembered by: it is read when the try is made.
  const test = useMutation({
    mutationFn: () => testConnection({ kind, ...whereItGoes(draft), password: draft.password }),
  })

  const change = (part: Partial<ConnectionDraft>) => {
    test.reset()
    onChange({ ...draft, ...part })
  }

  const canTry = hasWhereItGoes(draft) && draft.password !== '' && !test.isPending

  return (
    <>
      <div className="field-row">
        <div className="field">
          <label htmlFor={`${fieldId}-server`}>Server</label>
          <input
            id={`${fieldId}-server`}
            type="text"
            className="mono"
            value={draft.server}
            autoComplete="off"
            spellCheck={false}
            aria-describedby={`${fieldId}-server-hint`}
            onChange={(event) => change({ server: event.target.value })}
          />
        </div>
        <div className="field">
          <label htmlFor={`${fieldId}-port`}>Port</label>
          <input
            id={`${fieldId}-port`}
            type="text"
            inputMode="numeric"
            className="mono"
            value={draft.port}
            autoComplete="off"
            onChange={(event) => change({ port: event.target.value.replace(/\D/g, '') })}
          />
        </div>
      </div>
      <p className="field-hint after-row" id={`${fieldId}-server-hint`}>
        A host name or an address. It is the warehouse's database server that connects, so the name has to
        mean the right machine there: <span className="mono">localhost</span> is that server itself.
      </p>

      <div className="field">
        <label htmlFor={`${fieldId}-database`}>Connect through database</label>
        <input
          id={`${fieldId}-database`}
          type="text"
          className="mono"
          value={draft.database}
          autoComplete="off"
          spellCheck={false}
          aria-describedby={`${fieldId}-database-hint`}
          onChange={(event) => change({ database: event.target.value })}
        />
        <p className="field-hint" id={`${fieldId}-database-hint`}>
          A connection to a {kindLabels[kind]} always goes to one of its databases.{' '}
          <span className="mono">postgres</span> is there on most servers. The login must be allowed to
          connect to it.
        </p>
      </div>

      <div className="field-row even">
        <div className="field">
          <label htmlFor={`${fieldId}-login`}>Login</label>
          <input
            id={`${fieldId}-login`}
            type="text"
            className="mono"
            value={draft.login}
            autoComplete="off"
            spellCheck={false}
            onChange={(event) => change({ login: event.target.value })}
          />
        </div>
        <div className="field">
          <label htmlFor={`${fieldId}-password`}>{keepsPassword ? 'New password' : 'Password'}</label>
          <input
            id={`${fieldId}-password`}
            type="password"
            value={draft.password}
            autoComplete="new-password"
            aria-describedby={`${fieldId}-password-hint`}
            onChange={(event) => change({ password: event.target.value })}
          />
        </div>
      </div>
      <p className="field-hint after-row" id={`${fieldId}-password-hint`}>
        {keepsPassword
          ? 'Leave it empty to keep the password the database has. A new one is passed to the database, which keeps it with the connection.'
          : 'It is passed to the database, which keeps it with the connection. AbcDw keeps no copy and never shows it again.'}
      </p>

      <div className="try-connection">
        <button
          type="button"
          className="button"
          disabled={!canTry}
          title={keepsPassword && draft.password === '' ? 'Type the password to try where this goes' : undefined}
          onClick={() => test.mutate()}
        >
          Test Connection
        </button>
      </div>

      {test.isPending && <Loading label="Asking the server…" />}
      {test.isError && <ErrorNote error={test.error} />}
      {test.data &&
        (test.data.reached ? (
          <div className="note ok" role="status">
            <p>
              <strong>The server answered.</strong> It runs {productNames[kind]} {test.data.version}, and has{' '}
              {test.data.databases.length} {test.data.databases.length === 1 ? 'database' : 'databases'} that take
              connections: <span className="mono">{test.data.databases.join(', ')}</span>.
            </p>
          </div>
        ) : (
          <div className="note error" role="alert">
            <p>
              <strong>The server was not reached.</strong> {test.data.error}
            </p>
          </div>
        ))}
    </>
  )
}
