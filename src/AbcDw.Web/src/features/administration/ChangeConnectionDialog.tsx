import { useQueryClient } from '@tanstack/react-query'
import { useState, type FormEvent } from 'react'
import { administrationKeys } from '../../api/administration'
import {
  changeConnection,
  connectionKeys,
  previewChangeConnection,
  type Connection,
  type ConnectionChange,
} from '../../api/connections'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { Dialog } from '../../components/Dialog'
import { ConnectionFields } from './ConnectionFields'
import { draftOf, hasWhereItGoes, whereItGoes } from './connectionDraft'

interface ChangeConnectionDialogProps {
  connection: Connection
  onClose: () => void
}

/**
 * Asks where a connection is to go from now on, and for a new password when it is to get
 * one. The change is then shown as what it would do, and made when that is confirmed.
 */
export function ChangeConnectionDialog({ connection, onClose }: ChangeConnectionDialogProps) {
  const queryClient = useQueryClient()
  const [draft, setDraft] = useState(draftOf(connection))

  // The change that was asked for and has yet to be confirmed.
  const [change, setChange] = useState<ConnectionChange | null>(null)

  // A secret that is to be signed in with has to be picked. A typed password can be left out.
  const canReview = hasWhereItGoes(draft) && draft.secret !== ''

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (canReview) {
      // A secret that was picked is named. A password that was not typed is left out, and
      // the connection signs in as it did.
      setChange({
        ...whereItGoes(draft),
        ...(draft.secret !== null
          ? { passwordSecret: draft.secret }
          : draft.password === ''
            ? {}
            : { password: draft.password }),
      })
    }
  }

  return (
    <>
      <Dialog title={`Change connection ${connection.id}`} onClose={onClose} wide>
        <form className="dialog-form" onSubmit={submit} noValidate>
          <div className="dialog-body">
            <ConnectionFields kind={connection.kind} draft={draft} onChange={setDraft} keepsPassword />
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

      {change && (
        <ConfirmChangeDialog
          title={`Change connection ${connection.id}`}
          confirmLabel="Change connection"
          preview={() => previewChangeConnection(connection.id, change)}
          apply={() => changeConnection(connection.id, change)}
          onClose={() => setChange(null)}
          onDone={() => {
            void queryClient.invalidateQueries({ queryKey: connectionKeys.connection(connection.id) })
            void queryClient.invalidateQueries({ queryKey: connectionKeys.all, exact: true })
            // Which secret it signs in with, if any, may be another now.
            void queryClient.invalidateQueries({ queryKey: administrationKeys.secrets })
            onClose()
          }}
        >
          <p>
            The record of the connection and its link in the database are changed together. Everything that
            reads through the connection reads from where it goes after the change.{' '}
            {change.passwordSecret !== undefined
              ? `It signs in with the value of the secret ${change.passwordSecret} from now on, which is passed to the database. Only the name of the secret is recorded.`
              : change.password === undefined
                ? 'It signs in as it did: the database keeps the password it has.'
                : 'The database keeps the new password in place of the one it has.'}
          </p>
        </ConfirmChangeDialog>
      )}
    </>
  )
}
