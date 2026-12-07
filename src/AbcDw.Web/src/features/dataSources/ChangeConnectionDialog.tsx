import { useQueryClient } from '@tanstack/react-query'
import { useState, type FormEvent } from 'react'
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

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (hasWhereItGoes(draft)) {
      // A password that was not typed is left out, and the database keeps the one it has.
      setChange({ ...whereItGoes(draft), ...(draft.password === '' ? {} : { password: draft.password }) })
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
            <button type="submit" className="button primary" disabled={!hasWhereItGoes(draft)}>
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
            onClose()
          }}
        >
          <p>
            The record of the connection and its link in the database are changed together. Everything that
            reads through the connection reads from where it goes after the change.{' '}
            {change.password === undefined
              ? 'The database keeps the password it has.'
              : 'The database keeps the new password in place of the one it has.'}
          </p>
        </ConfirmChangeDialog>
      )}
    </>
  )
}
