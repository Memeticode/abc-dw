import { useMutation, useQuery } from '@tanstack/react-query'
import { useId } from 'react'
import { administrationKeys, getSecrets } from '../../api/administration'
import {
  connectionKeys,
  defaultDatabases,
  encryptionLabels,
  encryptions,
  getConnectionKinds,
  kindLabels,
  productNames,
  testConnection,
  type ConnectionEncryption,
  type ConnectionKind,
} from '../../api/connections'
import { ErrorNote, Loading } from '../../components/Feedback'
import { hasPassword, hasWhereItGoes, passwordOf, whereItGoes, type ConnectionDraft } from './connectionDraft'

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
    mutationFn: () => testConnection({ kind, ...whereItGoes(draft), ...passwordOf(draft) }),
  })

  // The secrets a connection can sign in with, by name. A value is never read here.
  const secrets = useQuery({ queryKey: administrationKeys.secrets, queryFn: getSecrets })
  const names = (secrets.data?.secrets ?? []).map((secret) => secret.name)

  // How this database can encrypt a connection of the kind: every way, unless it says otherwise.
  const kinds = useQuery({ queryKey: connectionKeys.kinds, queryFn: getConnectionKinds })
  const state = kinds.data?.find((each) => each.kind === kind)
  const ways = state?.encryptions ?? encryptions

  const change = (part: Partial<ConnectionDraft>) => {
    test.reset()
    onChange({ ...draft, ...part })
  }

  const canTry = hasWhereItGoes(draft) && hasPassword(draft) && !test.isPending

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
          <span className="mono">{defaultDatabases[kind]}</span> is there on most servers. The login must be
          allowed to connect to it.
        </p>
      </div>

      <div className="field">
        <label htmlFor={`${fieldId}-encryption`}>Encryption</label>
        <select
          id={`${fieldId}-encryption`}
          value={draft.encryption}
          aria-describedby={`${fieldId}-encryption-hint`}
          onChange={(event) => change({ encryption: event.target.value as ConnectionEncryption })}
        >
          {/* What a connection was given by other means is shown, and is not something to choose. */}
          {draft.encryption === 'Other' && (
            <option value="Other" disabled>
              {encryptionLabels.Other}
            </option>
          )}
          {/* A way this database cannot make is shown while the connection has it, to be changed. */}
          {draft.encryption !== 'Other' && !ways.includes(draft.encryption) && (
            <option value={draft.encryption} disabled>
              {encryptionLabels[draft.encryption]}
            </option>
          )}
          {ways.map((each) => (
            <option key={each} value={each}>
              {encryptionLabels[each]}
            </option>
          ))}
        </select>
        {state?.encryptionNote ? (
          <p className="field-hint" id={`${fieldId}-encryption-hint`}>
            {state.encryptionNote}
          </p>
        ) : (
          <p className="field-hint" id={`${fieldId}-encryption-hint`}>
            Whether what passes between the database and this server, the password included, is encrypted on its
            way. A server that offers no encryption is only reached with “{encryptionLabels.Prefer}”, and what
            passes is then not encrypted. Checking the certificate also
            proves who answers: the certificate has to be issued for the server's name by an authority the
            database server's system trusts.
          </p>
        )}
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
          <span className="field-label" id={`${fieldId}-signs-in`}>
            Signs in with
          </span>
          <div className="choice" role="group" aria-labelledby={`${fieldId}-signs-in`}>
            <button type="button" aria-pressed={draft.secret === null} onClick={() => change({ secret: null })}>
              A typed password
            </button>
            <button
              type="button"
              aria-pressed={draft.secret !== null}
              onClick={() => change({ secret: draft.secret ?? '', password: '' })}
            >
              A secret
            </button>
          </div>
        </div>
      </div>

      {draft.secret === null ? (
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
          <p className="field-hint" id={`${fieldId}-password-hint`}>
            {keepsPassword
              ? 'Leave it empty to keep the password the database has. A new one is passed to the database, which keeps it with the connection.'
              : 'It is passed to the database, which keeps it with the connection. AbcDw keeps no copy and never shows it again.'}
          </p>
        </div>
      ) : (
        <div className="field">
          <label htmlFor={`${fieldId}-secret`}>Secret</label>
          <select
            id={`${fieldId}-secret`}
            className="mono"
            value={draft.secret}
            disabled={names.length === 0}
            aria-describedby={`${fieldId}-secret-hint`}
            onChange={(event) => change({ secret: event.target.value })}
          >
            <option value="">{names.length === 0 ? 'There is no secret yet' : 'Choose a secret'}</option>
            {/* One that is named and no longer there is shown, so that it is not changed by looking at it. */}
            {draft.secret !== '' && !names.includes(draft.secret) && <option value={draft.secret}>{draft.secret}</option>}
            {names.map((name) => (
              <option key={name} value={name}>
                {name}
              </option>
            ))}
          </select>
          {secrets.isError && <ErrorNote error={secrets.error} onRetry={() => secrets.refetch()} />}
          <p className="field-hint" id={`${fieldId}-secret-hint`}>
            A secret of this deployment, from Secrets on this page. Its value is passed to the database as the
            password, and again whenever the secret is given another value. Only its name is recorded with the
            connection.
          </p>
        </div>
      )}

      <div className="try-connection">
        <button
          type="button"
          className="button"
          disabled={!canTry}
          title={
            keepsPassword && draft.secret === null && draft.password === ''
              ? 'Type the password to try where this goes'
              : undefined
          }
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
