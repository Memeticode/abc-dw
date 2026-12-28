import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { administrationKeys } from '../../api/administration'
import {
  connectionKeys,
  createConnection,
  getConnectionKinds,
  kindLabels,
  previewCreateConnection,
  type ConnectionKind,
  type ConnectionSettings,
} from '../../api/connections'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { ConnectionFields } from './ConnectionFields'
import { emptyDraft, hasPassword, hasWhereItGoes, passwordOf, whereItGoes } from './connectionDraft'

interface NewConnectionDialogProps {
  onClose: () => void
  /** Called with the new connection's ID once it has been made. */
  onCreated: (id: string) => void
}

/**
 * Asks for the ID of a new connection, where it goes, and its password. What was typed can
 * be tried first. It is then shown as the change it would make, and made when that is confirmed.
 */
export function NewConnectionDialog({ onClose, onCreated }: NewConnectionDialogProps) {
  const queryClient = useQueryClient()
  const formId = useId()
  const [id, setId] = useState('')
  const [kind, setKind] = useState<ConnectionKind>('Postgres')
  const [draft, setDraft] = useState(emptyDraft('Postgres'))

  // The connection that was asked for and has yet to be confirmed. The form stays open under
  // the confirmation, so that a connection that cannot be made can be put right.
  const [request, setRequest] = useState<{ id: string; settings: ConnectionSettings } | null>(null)

  // What the database can connect to may have changed since the page was opened.
  const kinds = useQuery({ queryKey: connectionKeys.kinds, queryFn: getConnectionKinds, staleTime: 0 })
  const state = kinds.data?.find((each) => each.kind === kind)
  const canBeMade = state?.availability === 'Available'

  const canReview = canBeMade && id.trim() !== '' && hasWhereItGoes(draft) && hasPassword(draft)

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (canReview) {
      setRequest({ id: id.trim(), settings: { kind, ...whereItGoes(draft), ...passwordOf(draft) } })
    }
  }

  return (
    <>
      <Dialog title="New connection" onClose={onClose} wide>
        <form className="dialog-form" onSubmit={submit} noValidate>
          <div className="dialog-body">
            <div className="field-row even">
              <div className="field">
                <label htmlFor={`${formId}-id`}>ID</label>
                <input
                  id={`${formId}-id`}
                  type="text"
                  className="mono"
                  value={id}
                  autoFocus
                  autoComplete="off"
                  spellCheck={false}
                  aria-describedby={`${formId}-id-hint`}
                  onChange={(event) => setId(event.target.value)}
                />
              </div>
              <div className="field">
                <label htmlFor={`${formId}-kind`}>Kind</label>
                <select
                  id={`${formId}-kind`}
                  value={kind}
                  onChange={(event) => {
                    const chosen = event.target.value as ConnectionKind
                    setKind(chosen)
                    setDraft(emptyDraft(chosen))
                  }}
                >
                  {(Object.keys(kindLabels) as ConnectionKind[]).map((each) => (
                    <option key={each} value={each}>
                      {kindLabels[each]}
                    </option>
                  ))}
                </select>
              </div>
            </div>
            <p className="field-hint after-row" id={`${formId}-id-hint`}>
              Lower-case letters, digits, and underscores, up to 52 characters. The ID names the connection's link
              in the database, so it cannot be changed later.
            </p>

            {kinds.isError && <ErrorNote error={kinds.error} onRetry={() => kinds.refetch()} />}
            {state && !canBeMade && (
              <div className="note warning" role="alert">
                <p>
                  <strong>This database cannot connect to a {kindLabels[kind]} yet.</strong>
                </p>
                <p>{state.reason}</p>
                {state.availability === 'CanBeEnabled' && (
                  <p>It can be enabled above the list of connections, where this kind is listed.</p>
                )}
              </div>
            )}

            <ConnectionFields kind={kind} draft={draft} onChange={setDraft} />
          </div>

          <footer className="dialog-footer">
            <button type="button" className="button" onClick={onClose}>
              Cancel
            </button>
            <button type="submit" className="button primary" disabled={!canReview}>
              Review
            </button>
          </footer>
        </form>
      </Dialog>

      {request && (
        <ConfirmChangeDialog
          title={`Create connection ${request.id}`}
          confirmLabel="Create connection"
          preview={() => previewCreateConnection(request.id, request.settings)}
          apply={() => createConnection(request.id, request.settings)}
          onClose={() => setRequest(null)}
          onDone={() => {
            // A connection of this ID that was read before it was deleted is not this one.
            void queryClient.resetQueries({ queryKey: connectionKeys.connection(request.id) })
            void queryClient.invalidateQueries({ queryKey: connectionKeys.all, exact: true })
            // The secret it names, when it names one, has one more connection that signs in with it.
            void queryClient.invalidateQueries({ queryKey: administrationKeys.secrets })
            onCreated(request.id)
          }}
        >
          <p>
            The connection is recorded, and a link named{' '}
            <span className="mono">connection_{request.id}</span> is made in the database, which keeps the
            password with it.{' '}
            {'passwordSecret' in request.settings && (
              <>
                The password is the value of the secret{' '}
                <span className="mono">{request.settings.passwordSecret}</span>, of which only the name is
                recorded.{' '}
              </>
            )}
            The server itself is not asked anything: whether it answers is shown in the list of connections.
          </p>
        </ConfirmChangeDialog>
      )}
    </>
  )
}
