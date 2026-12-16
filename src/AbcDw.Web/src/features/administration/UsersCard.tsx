import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { maxPasswordLength, maxUserNameLength, minPasswordLength, roleSays, userRoles, type UserRole } from '../../api/session'
import { addUser, changeUser, getUsers, removeUser, setUserPassword, userKeys, type User } from '../../api/users'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { KeyIcon, PencilIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { useAllowed } from '../../shell/session'
import { formatMoment } from '../referenceData/values'

/**
 * The deployment's users: who may sign in, and what each may do. An administrator adds
 * them, gives them another role or another password, keeps them from signing in, and takes
 * them away. Nobody does any of that to themselves, so there is always an administrator left.
 */
export function UsersCard() {
  const queryClient = useQueryClient()
  const allowed = useAllowed()
  const [adding, setAdding] = useState(false)
  const [changing, setChanging] = useState<User | null>(null)
  const [givingPassword, setGivingPassword] = useState<User | null>(null)
  const [removing, setRemoving] = useState<User | null>(null)
  const users = useQuery({ queryKey: userKeys.all, queryFn: getUsers })

  const refresh = () => void queryClient.invalidateQueries({ queryKey: userKeys.all })

  if (users.isPending) {
    return <Loading label="Loading the users…" />
  }

  if (users.isError) {
    return <ErrorNote error={users.error} onRetry={() => users.refetch()} />
  }

  return (
    <div className="connections-part">
      <header className="connections-head">
        <h3>Users</h3>
        {allowed.administer && (
          <button type="button" className="button primary small" onClick={() => setAdding(true)}>
            <PlusIcon />
            New user
          </button>
        )}
      </header>

      <div className="panel">
        <table className="grid plain definition connections users">
          <thead>
            <tr>
              <th scope="col">
                <span className="th-label">User</span>
              </th>
              <th scope="col">
                <span className="th-label">Role</span>
              </th>
              <th scope="col">
                <span className="th-label">Signing in</span>
              </th>
              <th scope="col">
                <span className="th-label">Added</span>
              </th>
              {allowed.administer && (
                <th scope="col" className="actions">
                  <span className="visually-hidden">Actions</span>
                </th>
              )}
            </tr>
          </thead>
          <tbody>
            {users.data.map((user) => (
              <tr key={user.name}>
                <td className="wrap">
                  <span className="mono">{user.name}</span>
                  {user.isYou && <span className="badge">You</span>}
                </td>
                <td className="wrap">
                  {user.role}
                  <div className="muted">{roleSays[user.role]}</div>
                </td>
                <td className="wrap">
                  <SigningIn user={user} />
                </td>
                <td className="wrap">
                  {formatMoment(user.createdAt)}
                  <div className="muted">by {user.createdBy ?? 'someone unknown'}</div>
                </td>
                {allowed.administer && (
                  <td className="actions">
                    {/* What one may do oneself is another administrator's to change. */}
                    {!user.isYou && (
                      <>
                        <button
                          type="button"
                          className="icon-button"
                          aria-label={`Change user ${user.name}`}
                          title="Change the role, or whether they may sign in"
                          onClick={() => setChanging(user)}
                        >
                          <PencilIcon />
                        </button>
                        <button
                          type="button"
                          className="icon-button"
                          aria-label={`Give user ${user.name} another password`}
                          title="Give another password"
                          onClick={() => setGivingPassword(user)}
                        >
                          <KeyIcon />
                        </button>
                        <button
                          type="button"
                          className="icon-button danger"
                          aria-label={`Remove user ${user.name}`}
                          title="Remove"
                          onClick={() => setRemoving(user)}
                        >
                          <TrashIcon />
                        </button>
                      </>
                    )}
                  </td>
                )}
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      {!allowed.administer && <p className="muted">Administrators add and change users.</p>}

      {adding && (
        <NewUserDialog
          taken={users.data.map((user) => user.name)}
          onClose={() => setAdding(false)}
          onDone={() => {
            setAdding(false)
            refresh()
          }}
        />
      )}

      {changing && (
        <ChangeUserDialog
          user={changing}
          onClose={() => setChanging(null)}
          onDone={() => {
            setChanging(null)
            refresh()
          }}
        />
      )}

      {givingPassword && (
        <GivePasswordDialog
          user={givingPassword}
          onClose={() => setGivingPassword(null)}
          onDone={() => {
            setGivingPassword(null)
            refresh()
          }}
        />
      )}

      {removing && (
        <RemoveUserDialog
          user={removing}
          onClose={() => setRemoving(null)}
          onDone={() => {
            setRemoving(null)
            refresh()
          }}
        />
      )}
    </div>
  )
}

/** Whether a user may sign in, and what stands in the way when something does. */
function SigningIn({ user }: { user: User }) {
  if (!user.isEnabled) {
    return <span className="badge danger">May not sign in</span>
  }

  if (!user.hasPassword) {
    return <span className="badge warn">Has no password</span>
  }

  if (user.lockedUntil !== null) {
    return (
      <>
        <span className="badge warn">Held back</span>
        <div className="muted">until {formatMoment(user.lockedUntil)}, after too many wrong passwords</div>
      </>
    )
  }

  return user.mustChangePassword ? (
    <>
      <span className="badge">With a password</span>
      <div className="muted">that someone else chose, to be changed when they next sign in</div>
    </>
  ) : (
    <span className="badge ok">With a password</span>
  )
}

/** A password that is easy to read out and hard to guess: 16 characters without the ones taken for one another. */
function suggestPassword() {
  const alphabet = 'abcdefghjkmnpqrstuvwxyz23456789'
  const picks = crypto.getRandomValues(new Uint32Array(16))
  const letters = Array.from(picks, (pick) => alphabet[pick % alphabet.length])
  return [0, 4, 8, 12].map((start) => letters.slice(start, start + 4).join('')).join('-')
}

/**
 * The field for a password that an administrator chooses for someone else. It is shown as
 * it is typed, since it has to be passed on, and is good for signing in once.
 */
function GivenPasswordField({ id, value, onChange }: { id: string; value: string; onChange: (value: string) => void }) {
  return (
    <div className="field">
      <label htmlFor={id}>Password to sign in with once</label>
      <div className="field-row">
        <input
          id={id}
          type="text"
          className="mono"
          value={value}
          maxLength={maxPasswordLength}
          autoComplete="off"
          spellCheck={false}
          aria-describedby={`${id}-hint`}
          onChange={(event) => onChange(event.target.value)}
        />
        <button type="button" className="button" onClick={() => onChange(suggestPassword())}>
          Suggest one
        </button>
      </div>
      <p className="field-hint" id={`${id}-hint`}>
        At least {minPasswordLength} characters. Pass it on to them where nobody else reads it. They are asked to
        choose one of their own as soon as they have signed in, and it is not shown here again.
      </p>
    </div>
  )
}

function RoleField({ id, value, onChange }: { id: string; value: UserRole; onChange: (value: UserRole) => void }) {
  return (
    <div className="field">
      <label htmlFor={id}>Role</label>
      <select id={id} value={value} aria-describedby={`${id}-hint`} onChange={(event) => onChange(event.target.value as UserRole)}>
        {userRoles.map((role) => (
          <option key={role} value={role}>
            {role}
          </option>
        ))}
      </select>
      <p className="field-hint" id={`${id}-hint`}>
        {roleSays[value]}
      </p>
    </div>
  )
}

function NewUserDialog({ taken, onClose, onDone }: { taken: string[]; onClose: () => void; onDone: () => void }) {
  const formId = useId()
  const [name, setName] = useState('')
  const [role, setRole] = useState<UserRole>('Consumer')
  const [password, setPassword] = useState('')
  const adding = useMutation({ mutationFn: () => addUser(name.trim(), role, password), onSuccess: onDone })
  const isTaken = taken.includes(name.trim())
  const ready = name.trim() !== '' && !isTaken && password.length >= minPasswordLength

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (ready && !adding.isPending) {
      adding.mutate()
    }
  }

  return (
    <Dialog title="New user" onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <div className="field">
            <label htmlFor={`${formId}-name`}>Name</label>
            <input
              id={`${formId}-name`}
              type="text"
              className="mono"
              value={name}
              maxLength={maxUserNameLength}
              autoFocus
              autoComplete="off"
              autoCapitalize="none"
              spellCheck={false}
              aria-describedby={`${formId}-name-hint`}
              onChange={(event) => setName(event.target.value)}
            />
            <p className="field-hint" id={`${formId}-name-hint`}>
              Lower-case letters, digits, and . _ - @, such as <span className="mono">ana</span> or{' '}
              <span className="mono">ana@example.com</span>. It is what they sign in with, and what their changes are
              recorded under, so it cannot be changed later.
            </p>
            {isTaken && <p className="field-error">There is a user of that name already.</p>}
          </div>
          <RoleField id={`${formId}-role`} value={role} onChange={setRole} />
          <GivenPasswordField id={`${formId}-password`} value={password} onChange={setPassword} />
          {adding.isError && <ErrorNote error={adding.error} />}
        </div>
        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={!ready || adding.isPending}>
            Add user
          </button>
        </footer>
      </form>
    </Dialog>
  )
}

function ChangeUserDialog({ user, onClose, onDone }: { user: User; onClose: () => void; onDone: () => void }) {
  const formId = useId()
  const [role, setRole] = useState<UserRole>(user.role)
  const [isEnabled, setIsEnabled] = useState(user.isEnabled)
  const changing = useMutation({ mutationFn: () => changeUser(user.name, role, isEnabled), onSuccess: onDone })
  const changed = role !== user.role || isEnabled !== user.isEnabled

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (changed && !changing.isPending) {
      changing.mutate()
    }
  }

  return (
    <Dialog title={`Change user ${user.name}`} onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <RoleField id={`${formId}-role`} value={role} onChange={setRole} />
          <div className="field">
            <label className="check-field" htmlFor={`${formId}-enabled`}>
              <input
                id={`${formId}-enabled`}
                type="checkbox"
                checked={isEnabled}
                onChange={(event) => setIsEnabled(event.target.checked)}
              />
              <span>May sign in</span>
            </label>
            <p className="field-hint">
              Someone who may not sign in is kept, with what they did recorded under their name, and can be let in
              again.
            </p>
          </div>
          <p className="field-hint">A change signs them out wherever they are signed in. They sign in again to what they may do now.</p>
          {changing.isError && <ErrorNote error={changing.error} />}
        </div>
        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={!changed || changing.isPending}>
            Change user
          </button>
        </footer>
      </form>
    </Dialog>
  )
}

function GivePasswordDialog({ user, onClose, onDone }: { user: User; onClose: () => void; onDone: () => void }) {
  const formId = useId()
  const [password, setPassword] = useState('')
  const giving = useMutation({ mutationFn: () => setUserPassword(user.name, password), onSuccess: onDone })
  const ready = password.length >= minPasswordLength

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (ready && !giving.isPending) {
      giving.mutate()
    }
  }

  return (
    <Dialog title={`Give user ${user.name} another password`} onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <p>
            For someone who forgot theirs, or is held back after too many wrong ones. The password they have stops
            working, and they are signed out wherever they are signed in.
          </p>
          <GivenPasswordField id={`${formId}-password`} value={password} onChange={setPassword} />
          {giving.isError && <ErrorNote error={giving.error} />}
        </div>
        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={!ready || giving.isPending}>
            Give password
          </button>
        </footer>
      </form>
    </Dialog>
  )
}

function RemoveUserDialog({ user, onClose, onDone }: { user: User; onClose: () => void; onDone: () => void }) {
  const removing = useMutation({ mutationFn: () => removeUser(user.name), onSuccess: onDone })

  return (
    <Dialog title={`Remove user ${user.name}`} onClose={onClose}>
      <div className="dialog-body">
        <p>
          <span className="mono">{user.name}</span> can no longer sign in, and is signed out wherever they are signed
          in. What they did stays recorded under their name.
        </p>
        <p className="muted">To keep someone out for a while, change them so that they may not sign in.</p>
        {removing.isError && <ErrorNote error={removing.error} />}
      </div>
      <footer className="dialog-footer">
        <button type="button" className="button" onClick={onClose}>
          Cancel
        </button>
        <button type="button" className="button danger solid" disabled={removing.isPending} onClick={() => removing.mutate()}>
          Remove user
        </button>
      </footer>
    </Dialog>
  )
}
