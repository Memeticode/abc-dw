import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { maxPasswordLength, maxUserNameLength, minPasswordLength, roleSays, userRoles, type UserRole } from '../../api/session'
import {
  getPasswordSignIn,
  getSignInMethods,
  passwordSignInKeys,
  signInMethodKeys,
  type SignInMethod,
} from '../../api/signInMethods'
import {
  addUser,
  changeUser,
  getUsers,
  isApiUser,
  removeUser,
  setUserPassword,
  setUserSignInMethod,
  userKeys,
  type User,
} from '../../api/users'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { KeyIcon, PencilIcon, PlusIcon, SignInIcon, TrashIcon } from '../../components/icons'
import { useAllowed } from '../../shell/session'
import { formatMoment } from '../referenceData/values'

/**
 * The deployment's users: who may sign in, and what each may do. An administrator adds
 * them, gives them another role or another password, says which sign-in method they sign in
 * with, keeps them from signing in, and takes them away. Nobody does any of that to
 * themselves, so there is always an administrator left. Some users come by themselves: a
 * sign-in method that lets in more than those who were added makes someone a user the first
 * time they sign in, and one that goes by the provider's groups gives them their role. The
 * API users, which systems sign in as with a token, are listed apart, by `ApiUsersCard`.
 */
export function UsersCard() {
  const queryClient = useQueryClient()
  const allowed = useAllowed()
  const [adding, setAdding] = useState(false)
  const [changing, setChanging] = useState<User | null>(null)
  const [givingPassword, setGivingPassword] = useState<User | null>(null)
  const [changingWayIn, setChangingWayIn] = useState<User | null>(null)
  const [removing, setRemoving] = useState<User | null>(null)
  const users = useQuery({ queryKey: userKeys.all, queryFn: getUsers })

  // The sign-in methods a user can sign in with. A database that keeps none yet has none to pick.
  const methods = useQuery({ queryKey: signInMethodKeys.all, queryFn: getSignInMethods, retry: false })
  const allMethods = methods.data?.methods ?? []

  // Whether a password is taken from administrators alone, so that nobody else is offered one.
  const passwords = useQuery({ queryKey: passwordSignInKeys.all, queryFn: getPasswordSignIn, retry: false })
  const passwordsAreForAdministrators = passwords.data?.administratorsOnly ?? false

  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: userKeys.all })
    // How many users sign in with each method is said with the methods, and who has a password with the passwords.
    void queryClient.invalidateQueries({ queryKey: signInMethodKeys.all })
    void queryClient.invalidateQueries({ queryKey: passwordSignInKeys.all })
  }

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
            {users.data.filter((user) => !isApiUser(user)).map((user) => (
              <tr key={user.name}>
                <td className="wrap">
                  <span className="mono">{user.name}</span>
                  {user.isYou && <span className="badge">You</span>}
                </td>
                <td className="wrap">
                  {user.role}
                  <div className="muted">{roleSays[user.role]}</div>
                  {user.roleIsFromProvider && <div className="muted">Given by their groups at {user.signInMethodName}.</div>}
                </td>
                <td className="wrap">
                  <SigningIn user={user} />
                </td>
                <td className="wrap">
                  {formatMoment(user.createdAt)}
                  <div className="muted">
                    {cameByThemselves(user) ? 'when they first signed in' : `by ${user.createdBy ?? 'someone unknown'}`}
                  </div>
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
                        {allMethods.length > 0 && (
                          <button
                            type="button"
                            className="icon-button"
                            aria-label={`Change how user ${user.name} signs in`}
                            title="Sign in with a sign-in method"
                            onClick={() => setChangingWayIn(user)}
                          >
                            <SignInIcon />
                          </button>
                        )}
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
          methods={allMethods}
          passwordsAreForAdministrators={passwordsAreForAdministrators}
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
          passwordsAreForAdministrators={passwordsAreForAdministrators}
          onClose={() => setGivingPassword(null)}
          onDone={() => {
            setGivingPassword(null)
            refresh()
          }}
        />
      )}

      {changingWayIn && (
        <SignInMethodDialog
          user={changingWayIn}
          methods={allMethods}
          onClose={() => setChangingWayIn(null)}
          onDone={() => {
            setChangingWayIn(null)
            refresh()
          }}
        />
      )}

      {removing && (
        <RemoveUserDialog
          user={removing}
          method={allMethods.find((method) => method.id === removing.signInMethod)}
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

/** Whether a user was made when they first signed in with a sign-in method, which is then who added them. */
const cameByThemselves = (user: User) => user.createdBy?.startsWith('sign-in method ') ?? false

/** Whether a user may sign in, and what stands in the way when something does. */
function SigningIn({ user }: { user: User }) {
  if (!user.isEnabled) {
    return <span className="badge danger">May not sign in</span>
  }

  if (user.signInMethod !== null) {
    return (
      <>
        <span className={user.linkedAt === null ? 'badge' : 'badge ok'}>With {user.signInMethodName}</span>
        <div className="muted">
          as <span className="mono">{user.nameAtProvider}</span>
          {user.linkedAt === null ? ', and has not signed in yet' : `, first on ${formatMoment(user.linkedAt)}`}
        </div>
      </>
    )
  }

  if (!user.hasPassword) {
    return <span className="badge warn">Has nothing to sign in with</span>
  }

  if (user.passwordIsNotTaken) {
    return (
      <>
        <span className="badge warn">Password not taken</span>
        <div className="muted">passwords are for administrators here, so they sign in once they have a sign-in method</div>
      </>
    )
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

/** The field for a role: any of them, or the ones that are given, as an API user is no administrator. */
export function RoleField({
  id,
  value,
  onChange,
  roles = userRoles,
}: {
  id: string
  value: UserRole
  onChange: (value: UserRole) => void
  roles?: readonly UserRole[]
}) {
  return (
    <div className="field">
      <label htmlFor={id}>Role</label>
      <select id={id} value={value} aria-describedby={`${id}-hint`} onChange={(event) => onChange(event.target.value as UserRole)}>
        {roles.map((role) => (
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

/** The field for what the provider of a sign-in method calls a user, which is their name here unless it is said. */
function NameAtProviderField({
  id,
  method,
  userName,
  value,
  onChange,
}: {
  id: string
  method: SignInMethod
  userName: string
  value: string
  onChange: (value: string) => void
}) {
  return (
    <div className="field">
      <label htmlFor={id}>
        <span>Name at {method.name}</span>
        <span className="field-kind">Optional</span>
      </label>
      <input
        id={id}
        type="text"
        className="mono"
        value={value}
        placeholder={userName}
        autoComplete="off"
        autoCapitalize="none"
        spellCheck={false}
        aria-describedby={`${id}-hint`}
        onChange={(event) => onChange(event.target.value)}
      />
      <p className="field-hint" id={`${id}-hint`}>
        What {method.name} calls them, by which they are told the first time they come:{' '}
        {method.kind === 'ActiveDirectory' ? 'the name they sign in to Windows with, such as ana' : 'often their address there'}.
        Left empty, it is their name here. Capitals do not matter.
      </p>
    </div>
  )
}

interface NewUserDialogProps {
  /** The names that are taken, which a new user cannot have. */
  taken: string[]
  /** The sign-in methods there are, one of which the user can sign in with in place of a password. */
  methods: SignInMethod[]
  /** Whether a password is taken from administrators alone, so that nobody else is given one. */
  passwordsAreForAdministrators: boolean
  onClose: () => void
  onDone: () => void
}

function NewUserDialog({ taken, methods, passwordsAreForAdministrators, onClose, onDone }: NewUserDialogProps) {
  const formId = useId()
  const [name, setName] = useState('')
  const [role, setRole] = useState<UserRole>('Consumer')
  const [password, setPassword] = useState('')

  // What they sign in with: a password, which is the empty choice, or the method of an ID.
  const [wayIn, setWayIn] = useState('')
  const [nameAtProvider, setNameAtProvider] = useState('')
  const method = methods.find((each) => each.id === wayIn)
  const adding = useMutation({
    mutationFn: () =>
      addUser(
        name.trim(),
        role,
        method ? { signInMethod: method.id, nameAtProvider: nameAtProvider.trim() === '' ? null : nameAtProvider.trim() } : { password },
      ),
    onSuccess: onDone,
  })
  const isTaken = taken.includes(name.trim())

  // A password for someone it is not taken from would be kept and never used.
  const passwordIsNotTaken = method === undefined && passwordsAreForAdministrators && role !== 'Administrator'
  const ready =
    name.trim() !== '' && !isTaken && !passwordIsNotTaken && (method !== undefined || password.length >= minPasswordLength)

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
              <span className="mono">ana@example.com</span>. It is what their changes are recorded under, so it
              cannot be changed later.
            </p>
            {isTaken && <p className="field-error">There is a user of that name already.</p>}
          </div>
          <RoleField id={`${formId}-role`} value={role} onChange={setRole} />
          {methods.length > 0 && (
            <div className="field">
              <label htmlFor={`${formId}-way-in`}>Signs in with</label>
              <select id={`${formId}-way-in`} value={wayIn} onChange={(event) => setWayIn(event.target.value)}>
                <option value="">A password</option>
                {methods.map((each) => (
                  <option key={each.id} value={each.id}>
                    {each.name}
                    {each.isEnabled ? '' : ' (not offered)'}
                  </option>
                ))}
              </select>
            </div>
          )}
          {method && method.whoGetsIn !== 'ThoseAdded' && (
            <p className="field-hint after-row">
              {method.whoGetsIn === 'ThoseWithARole'
                ? `People come in through ${method.name} by themselves, with the role their groups there give. The role chosen here is replaced by that one when they first sign in, so someone is added here only to have another name than ${method.name} calls them.`
                : `People come in through ${method.name} by themselves, as consumers. Someone is added here to have their role, or another name than ${method.name} calls them, from the first time they come.`}
            </p>
          )}
          {method ? (
            <NameAtProviderField
              id={`${formId}-name-at-provider`}
              method={method}
              userName={name.trim()}
              value={nameAtProvider}
              onChange={setNameAtProvider}
            />
          ) : passwordIsNotTaken ? (
            <div className="note warning" role="status">
              <p>
                Passwords are for administrators in this deployment, so one would not be taken from{' '}
                {role === 'Consumer' ? 'a consumer' : 'an engineer'}.{' '}
                {methods.length > 0 ? 'Pick the sign-in method they sign in with.' : 'There is no sign-in method for them to sign in with yet.'}
              </p>
            </div>
          ) : (
            <GivenPasswordField id={`${formId}-password`} value={password} onChange={setPassword} />
          )}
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

interface ChangeUserDialogProps {
  user: User
  /** The roles the user can be given, when not any: an API user is no administrator. */
  roles?: readonly UserRole[]
  onClose: () => void
  onDone: () => void
}

export function ChangeUserDialog({ user, roles, onClose, onDone }: ChangeUserDialogProps) {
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
          {user.roleIsFromProvider ? (
            <div className="field">
              <span className="field-label">Role</span>
              <p>
                {user.role}, given by their groups at {user.signInMethodName}.
              </p>
              <p className="field-hint">
                Their role is what {user.signInMethodName} says of their groups each time they sign in, so it is changed
                there. Whether they may sign in is said here, and holds whatever {user.signInMethodName} says.
              </p>
            </div>
          ) : (
            <RoleField id={`${formId}-role`} value={role} onChange={setRole} roles={roles} />
          )}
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

interface GivePasswordDialogProps {
  user: User
  /** Whether a password is taken from administrators alone, so that nobody else is given one. */
  passwordsAreForAdministrators: boolean
  onClose: () => void
  onDone: () => void
}

function GivePasswordDialog({ user, passwordsAreForAdministrators, onClose, onDone }: GivePasswordDialogProps) {
  const formId = useId()
  const [password, setPassword] = useState('')
  const giving = useMutation({ mutationFn: () => setUserPassword(user.name, password), onSuccess: onDone })

  // A password for someone it is not taken from would be kept and never used.
  const isNotTaken = passwordsAreForAdministrators && user.role !== 'Administrator'
  const ready = password.length >= minPasswordLength && !isNotTaken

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
          {user.signInMethod === null ? (
            <p>
              For someone who forgot theirs, or is held back after too many wrong ones. The password they have stops
              working, and they are signed out wherever they are signed in.
            </p>
          ) : (
            <p>
              They sign in with {user.signInMethodName} now. Given a password, they sign in with the password from then
              on and no longer with {user.signInMethodName}, and they are signed out wherever they are signed in.
            </p>
          )}
          {isNotTaken ? (
            <div className="note warning" role="status">
              <p>
                Passwords are for administrators in this deployment, so one would not be taken from{' '}
                <span className="mono">{user.name}</span>. They sign in with a sign-in method.
              </p>
            </div>
          ) : (
            <GivenPasswordField id={`${formId}-password`} value={password} onChange={setPassword} />
          )}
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

interface SignInMethodDialogProps {
  user: User
  /** The sign-in methods there are. There is at least one. */
  methods: SignInMethod[]
  onClose: () => void
  onDone: () => void
}

/**
 * Says that a user signs in with a sign-in method from now on, and what its provider calls
 * them. Said of one who signs in with the method already, it has them told by the name again
 * the next time they come, as when the provider was set up anew.
 */
function SignInMethodDialog({ user, methods, onClose, onDone }: SignInMethodDialogProps) {
  const formId = useId()
  const [methodId, setMethodId] = useState(user.signInMethod ?? methods[0].id)
  const [nameAtProvider, setNameAtProvider] = useState(user.nameAtProvider ?? '')
  const method = methods.find((each) => each.id === methodId) ?? methods[0]
  const changing = useMutation({
    mutationFn: () => setUserSignInMethod(user.name, method.id, nameAtProvider.trim() === '' ? null : nameAtProvider.trim()),
    onSuccess: onDone,
  })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (!changing.isPending) {
      changing.mutate()
    }
  }

  return (
    <Dialog title={`Change how user ${user.name} signs in`} onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          {user.signInMethod === null ? (
            <p>
              They sign in with a password now. Signing in with a sign-in method, their password stops working, and
              they are signed out wherever they are signed in.
            </p>
          ) : (
            <p>
              They sign in with {user.signInMethodName} as <span className="mono">{user.nameAtProvider}</span> now.
              Said again, they are told by the name the next time they come, whoever the provider knew them as before,
              and they are signed out wherever they are signed in.
            </p>
          )}
          <div className="field">
            <label htmlFor={`${formId}-method`}>Signs in with</label>
            <select id={`${formId}-method`} value={method.id} onChange={(event) => setMethodId(event.target.value)}>
              {methods.map((each) => (
                <option key={each.id} value={each.id}>
                  {each.name}
                  {each.isEnabled ? '' : ' (not offered)'}
                </option>
              ))}
            </select>
          </div>
          <NameAtProviderField
            id={`${formId}-name-at-provider`}
            method={method}
            userName={user.name}
            value={nameAtProvider}
            onChange={setNameAtProvider}
          />
          <p className="field-hint">To have them sign in with a password again, give them one.</p>
          {changing.isError && <ErrorNote error={changing.error} />}
        </div>
        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={changing.isPending}>
            Sign in with {method.name}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}

interface RemoveUserDialogProps {
  user: User
  /** The sign-in method the user signs in with, when they sign in with one that is known. */
  method?: SignInMethod
  onClose: () => void
  onDone: () => void
}

export function RemoveUserDialog({ user, method, onClose, onDone }: RemoveUserDialogProps) {
  const removing = useMutation({ mutationFn: () => removeUser(user.name), onSuccess: onDone })

  // A method that lets in more than those who were added makes them a user again when they next come.
  const comesBackThrough = method !== undefined && method.whoGetsIn !== 'ThoseAdded' ? method : null

  return (
    <Dialog title={`Remove user ${user.name}`} onClose={onClose}>
      <div className="dialog-body">
        <p>
          <span className="mono">{user.name}</span> can no longer sign in, and is signed out wherever they are signed
          in. What they did stays recorded under their name.
        </p>
        {comesBackThrough ? (
          <div className="note warning" role="status">
            <p>
              {comesBackThrough.name} lets in{' '}
              {comesBackThrough.whoGetsIn === 'Everyone' ? 'everyone it signs in' : 'whoever it gives a role'}, so they are
              a user again the next time they sign in there. To keep them out, change them so that they may not sign
              in.
            </p>
          </div>
        ) : (
          <p className="muted">To keep someone out for a while, change them so that they may not sign in.</p>
        )}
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
