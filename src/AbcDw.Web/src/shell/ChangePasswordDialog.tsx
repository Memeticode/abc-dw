import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { changePassword, isChosenPassword, maxPasswordLength, sessionKeys } from '../api/session'
import { Dialog } from '../components/Dialog'
import { ErrorNote } from '../components/Feedback'
import { NewPasswordFields } from './NewPasswordFields'

/**
 * Lets the user who is signed in choose another password. The one they have is asked for,
 * since an open browser is not proof of who sits at it. Every other session they have ends
 * with the password it was begun with, and this browser stays signed in.
 */
export function ChangePasswordDialog({ onClose }: { onClose: () => void }) {
  const formId = useId()
  const queryClient = useQueryClient()
  const [current, setCurrent] = useState('')
  const [password, setPassword] = useState('')
  const [again, setAgain] = useState('')
  const changing = useMutation({
    mutationFn: () => changePassword(current, password),
    onSuccess: (session) => {
      queryClient.setQueryData(sessionKeys.session, session)
      onClose()
    },
  })
  const ready = current !== '' && isChosenPassword(password, again)

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (ready && !changing.isPending) {
      changing.mutate()
    }
  }

  return (
    <Dialog title="Change your password" onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <div className="field">
            <label htmlFor={`${formId}-current`}>The password you have now</label>
            <input
              id={`${formId}-current`}
              type="password"
              value={current}
              maxLength={maxPasswordLength}
              autoFocus
              autoComplete="current-password"
              onChange={(event) => setCurrent(event.target.value)}
            />
          </div>
          <NewPasswordFields
            formId={formId}
            label="New password"
            password={password}
            again={again}
            onPassword={setPassword}
            onAgain={setAgain}
          />
          <p className="field-hint">Wherever else you are signed in, you are signed out. Here you stay signed in.</p>
          {changing.isError && <ErrorNote error={changing.error} />}
        </div>
        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={!ready || changing.isPending}>
            Change password
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
