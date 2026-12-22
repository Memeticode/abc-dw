import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { maxUserNameLength, roleSays, type UserRole } from '../../api/session'
import {
  addApiUser,
  createUserToken,
  defaultTokenLifetime,
  getUsers,
  isApiUser,
  maxTokenLabelLength,
  revokeUserToken,
  tokenLifetimes,
  userKeys,
  type TokenLifetime,
  type User,
  type UserToken,
} from '../../api/users'
import { CopyableValue } from '../../components/CopyableValue'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { KeyIcon, PencilIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { useAllowed } from '../../shell/session'
import { formatMoment } from '../referenceData/values'
import { ChangeUserDialog, RemoveUserDialog, RoleField } from './UsersCard'

/** What an API user can be: a token is made for no administrator. */
const apiUserRoles: readonly UserRole[] = ['Consumer', 'Engineer']

/**
 * The deployment's API users: the users that stand for systems that are no browser, such as
 * what starts a refresh from outside. Each signs in with a token in place of a password or a
 * sign-in method, is a consumer or an engineer, and is otherwise a user like any other: what
 * the system does is recorded under its name and held to its role. An administrator adds
 * one with its first token, makes more tokens for it, takes tokens away, and removes it.
 */
export function ApiUsersCard() {
  const queryClient = useQueryClient()
  const allowed = useAllowed()
  const [adding, setAdding] = useState(false)
  const [changing, setChanging] = useState<User | null>(null)
  const [removing, setRemoving] = useState<User | null>(null)

  // Whose tokens are open, by name: the list is read again while they are, as tokens are made and taken away.
  const [managing, setManaging] = useState<string | null>(null)
  const users = useQuery({ queryKey: userKeys.all, queryFn: getUsers })
  const refresh = () => void queryClient.invalidateQueries({ queryKey: userKeys.all })

  // The list of users above this one says that they are being read, or why they could not be.
  if (!users.isSuccess) {
    return null
  }

  const apiUsers = users.data.filter(isApiUser)
  const managed = apiUsers.find((user) => user.name === managing)

  return (
    <div className="connections-part">
      <header className="connections-head">
        <h3>API users</h3>
        {allowed.administer && (
          <button type="button" className="button primary small" onClick={() => setAdding(true)}>
            <PlusIcon />
            New API user
          </button>
        )}
      </header>

      {apiUsers.length === 0 ? (
        <p className="muted">
          There is no API user yet. One is added for a system that is no browser, such as what starts a refresh from
          outside: it signs in with a token, and what it does is recorded under its name.
        </p>
      ) : (
        <div className="panel">
          <table className="grid plain definition connections users">
            <thead>
              <tr>
                <th scope="col">
                  <span className="th-label">API user</span>
                </th>
                <th scope="col">
                  <span className="th-label">Role</span>
                </th>
                <th scope="col">
                  <span className="th-label">Tokens</span>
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
              {apiUsers.map((user) => (
                <tr key={user.name}>
                  <td className="wrap">
                    <span className="mono">{user.name}</span>
                  </td>
                  <td className="wrap">
                    {user.role}
                    <div className="muted">{roleSays[user.role]}</div>
                  </td>
                  <td className="wrap">
                    <TokensOf user={user} />
                  </td>
                  <td className="wrap">
                    {formatMoment(user.createdAt)}
                    <div className="muted">by {user.createdBy ?? 'someone unknown'}</div>
                  </td>
                  {allowed.administer && (
                    <td className="actions">
                      <button
                        type="button"
                        className="icon-button"
                        aria-label={`Change API user ${user.name}`}
                        title="Change the role, or whether it may sign in"
                        onClick={() => setChanging(user)}
                      >
                        <PencilIcon />
                      </button>
                      <button
                        type="button"
                        className="icon-button"
                        aria-label={`Tokens of API user ${user.name}`}
                        title="Tokens"
                        onClick={() => setManaging(user.name)}
                      >
                        <KeyIcon />
                      </button>
                      <button
                        type="button"
                        className="icon-button danger"
                        aria-label={`Remove API user ${user.name}`}
                        title="Remove"
                        onClick={() => setRemoving(user)}
                      >
                        <TrashIcon />
                      </button>
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {adding && (
        <NewApiUserDialog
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
          roles={apiUserRoles}
          onClose={() => setChanging(null)}
          onDone={() => {
            setChanging(null)
            refresh()
          }}
        />
      )}

      {managed && <TokensDialog user={managed} onChanged={refresh} onClose={() => setManaging(null)} />}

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

/** How an API user stands with its tokens: whether one is taken, and when the next of them expires. */
function TokensOf({ user }: { user: User }) {
  if (!user.isEnabled) {
    return <span className="badge danger">May not sign in</span>
  }

  const taken = user.tokens.filter((token) => !token.isExpired)
  const expired = user.tokens.length - taken.length
  if (taken.length === 0) {
    return (
      <>
        <span className="badge warn">Token expired</span>
        <div className="muted">so the system is refused, until another is made for it</div>
      </>
    )
  }

  const next = taken.reduce((first, token) => (token.expiresAt < first.expiresAt ? token : first))
  return (
    <>
      {taken.some((token) => token.expiresSoon) ? (
        <span className="badge warn">Token expires soon</span>
      ) : (
        <span className="badge ok">With a token</span>
      )}
      <div className="muted">
        {taken.length === 1 ? '1 token' : `${taken.length} tokens`}, {taken.length === 1 ? 'which' : 'the next of which'} expires on{' '}
        {formatMoment(next.expiresAt)}
        {expired > 0 && `, and ${expired} that ${expired === 1 ? 'has' : 'have'} expired`}
      </div>
    </>
  )
}

/** The fields that say what a new token is for and how long it is taken. */
function TokenFields({
  id,
  label,
  onLabel,
  lifetime,
  onLifetime,
  takenLabels = [],
}: {
  id: string
  label: string
  onLabel: (label: string) => void
  lifetime: TokenLifetime
  onLifetime: (lifetime: TokenLifetime) => void
  /** The labels the user's tokens have, each of which a user has once. */
  takenLabels?: string[]
}) {
  return (
    <>
      <div className="field">
        <label htmlFor={`${id}-label`}>Token label</label>
        <input
          id={`${id}-label`}
          type="text"
          value={label}
          maxLength={maxTokenLabelLength}
          autoComplete="off"
          aria-describedby={`${id}-label-hint`}
          onChange={(event) => onLabel(event.target.value)}
        />
        <p className="field-hint" id={`${id}-label-hint`}>
          What the token is for, such as the system that is given it: <span className="mono">Airflow production</span>.
        </p>
        {takenLabels.includes(label.trim()) && <p className="field-error">It has a token of that label already.</p>}
      </div>
      <div className="field">
        <label htmlFor={`${id}-lifetime`}>Expires after</label>
        <select
          id={`${id}-lifetime`}
          value={lifetime}
          aria-describedby={`${id}-lifetime-hint`}
          onChange={(event) => onLifetime(Number(event.target.value) as TokenLifetime)}
        >
          {tokenLifetimes.map((days) => (
            <option key={days} value={days}>
              {days} days
            </option>
          ))}
        </select>
        <p className="field-hint" id={`${id}-lifetime-hint`}>
          From then on the token is refused. Another is made before that: the list of API users says so from two
          weeks ahead.
        </p>
      </div>
    </>
  )
}

/** A token that was just made, which is shown this once: what is kept of it cannot be signed in with. */
function IssuedToken({ id, token, userName }: { id: string; token: string; userName: string }) {
  return (
    <div className="note warning issued-token" role="status">
      <p>
        <strong>This token is shown once.</strong> Copy it now and give it to the system that is to sign in as{' '}
        <span className="mono">{userName}</span>. It is kept nowhere it can be read again: a token that is lost is
        replaced by another, and taken away.
      </p>
      <CopyableValue id={id} value={token} label="The token" />
      <p>
        The system sends it with every request, as the header <span className="mono">Authorization: Bearer</span> and
        the token.
      </p>
    </div>
  )
}

interface NewApiUserDialogProps {
  /** The names that are taken, which a new user cannot have. */
  taken: string[]
  onClose: () => void
  onDone: () => void
}

function NewApiUserDialog({ taken, onClose, onDone }: NewApiUserDialogProps) {
  const formId = useId()
  const [name, setName] = useState('')
  const [role, setRole] = useState<UserRole>('Consumer')
  const [label, setLabel] = useState('')
  const [lifetime, setLifetime] = useState<TokenLifetime>(defaultTokenLifetime)
  const adding = useMutation({ mutationFn: () => addApiUser(name.trim(), role, label.trim(), lifetime) })
  const isTaken = taken.includes(name.trim())
  const ready = name.trim() !== '' && !isTaken && label.trim() !== ''

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (ready && !adding.isPending) {
      adding.mutate()
    }
  }

  // Added, the user is there whichever way the dialog is closed, and its token is shown until it is.
  if (adding.isSuccess) {
    return (
      <Dialog title={`API user ${adding.data.name} was added`} wide onClose={onDone}>
        <div className="dialog-body">
          <IssuedToken id={`${formId}-token`} token={adding.data.issuedToken ?? ''} userName={adding.data.name} />
        </div>
        <footer className="dialog-footer">
          <button type="button" className="button primary" onClick={onDone}>
            Done
          </button>
        </footer>
      </Dialog>
    )
  }

  return (
    <Dialog title="New API user" onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <p>
            For a system that is no browser, such as what starts a refresh from outside. It signs in with a token, and
            what it does is recorded under the name it is given here.
          </p>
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
              Lower-case letters, digits, and . _ - @, such as <span className="mono">nightly_refresh</span>. It is
              what the system's changes are recorded under, so it cannot be changed later.
            </p>
            {isTaken && <p className="field-error">There is a user of that name already.</p>}
          </div>
          <RoleField id={`${formId}-role`} value={role} onChange={setRole} roles={apiUserRoles} />
          <p className="field-hint after-row">
            Starting a refresh takes an engineer. An API user is never an administrator: a token is kept by a system,
            where more can read it than a password in someone's head.
          </p>
          <TokenFields id={`${formId}-token`} label={label} onLabel={setLabel} lifetime={lifetime} onLifetime={setLifetime} />
          {adding.isError && <ErrorNote error={adding.error} />}
        </div>
        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={!ready || adding.isPending}>
            Add API user
          </button>
        </footer>
      </form>
    </Dialog>
  )
}

interface TokensDialogProps {
  user: User
  /** Called when a token was made or taken away, so that the list is read again. */
  onChanged: () => void
  onClose: () => void
}

/** The tokens of an API user: each with what is kept of it, another to make, and one to take away. */
function TokensDialog({ user, onChanged, onClose }: TokensDialogProps) {
  const formId = useId()
  const [label, setLabel] = useState('')
  const [lifetime, setLifetime] = useState<TokenLifetime>(defaultTokenLifetime)
  const [revoking, setRevoking] = useState<UserToken | null>(null)
  const making = useMutation({
    mutationFn: () => createUserToken(user.name, label.trim(), lifetime),
    onSuccess: () => {
      setLabel('')
      onChanged()
    },
  })
  const revoke = useMutation({
    mutationFn: (token: UserToken) => revokeUserToken(user.name, token.id),
    onSuccess: () => {
      setRevoking(null)
      onChanged()
    },
  })
  const labels = user.tokens.map((token) => token.label)
  const ready = label.trim() !== '' && !labels.includes(label.trim())

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (ready && !making.isPending) {
      making.mutate()
    }
  }

  return (
    <Dialog title={`Tokens of API user ${user.name}`} wide onClose={onClose}>
      <div className="dialog-body tokens-dialog">
        <div className="panel">
          <table className="grid plain definition connections">
            <thead>
              <tr>
                <th scope="col">
                  <span className="th-label">Token</span>
                </th>
                <th scope="col">
                  <span className="th-label">Made</span>
                </th>
                <th scope="col">
                  <span className="th-label">Last used</span>
                </th>
                <th scope="col">
                  <span className="th-label">Expires</span>
                </th>
                <th scope="col" className="actions">
                  <span className="visually-hidden">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {user.tokens.map((token) => (
                <tr key={token.id}>
                  <td className="wrap">{token.label}</td>
                  <td className="wrap">
                    {formatMoment(token.createdAt)}
                    <div className="muted">by {token.createdBy ?? 'someone unknown'}</div>
                  </td>
                  <td className="wrap">{token.lastUsedAt === null ? <span className="muted">Never</span> : formatMoment(token.lastUsedAt)}</td>
                  <td className="wrap">
                    {formatMoment(token.expiresAt)}
                    {token.isExpired && (
                      <div>
                        <span className="badge warn">Expired</span>
                      </div>
                    )}
                    {token.expiresSoon && (
                      <div>
                        <span className="badge warn">Expires soon</span>
                      </div>
                    )}
                  </td>
                  <td className="actions">
                    <button
                      type="button"
                      className="button small danger"
                      disabled={user.tokens.length === 1}
                      title={
                        user.tokens.length === 1
                          ? 'An API user keeps at least one token. Make another first, or remove the API user.'
                          : 'Take the token away'
                      }
                      aria-label={`Revoke token ${token.label}`}
                      onClick={() => setRevoking(token)}
                    >
                      Revoke
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>

        {revoking && (
          <div className="note warning" role="group" aria-label={`Revoke token ${revoking.label}`}>
            <p>
              Revoke <strong>{revoking.label}</strong>? Whatever signs in with it is refused from then on, and it cannot
              be brought back: another token is made in its place.
            </p>
            {revoke.isError && <ErrorNote error={revoke.error} />}
            <div className="token-choice">
              <button type="button" className="button" onClick={() => setRevoking(null)}>
                Keep it
              </button>
              <button type="button" className="button danger" disabled={revoke.isPending} onClick={() => revoke.mutate(revoking)}>
                Revoke token
              </button>
            </div>
          </div>
        )}

        {making.isSuccess && <IssuedToken id={`${formId}-issued`} token={making.data.token} userName={user.name} />}

        <form onSubmit={submit} noValidate>
          <h3>Another token</h3>
          <p className="field-hint after-row">
            To put one in the place of another without the system being stopped: make the new one, give it to the
            system, and then revoke the old one.
          </p>
          <TokenFields
            id={`${formId}-new`}
            label={label}
            onLabel={setLabel}
            lifetime={lifetime}
            onLifetime={setLifetime}
            takenLabels={labels}
          />
          {making.isError && <ErrorNote error={making.error} />}
          <div>
            <button type="submit" className="button primary" disabled={!ready || making.isPending}>
              Make token
            </button>
          </div>
        </form>
      </div>
      <footer className="dialog-footer">
        <button type="button" className="button" onClick={onClose}>
          Close
        </button>
      </footer>
    </Dialog>
  )
}
