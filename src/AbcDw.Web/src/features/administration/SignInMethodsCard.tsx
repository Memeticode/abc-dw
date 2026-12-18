import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { Link } from 'react-router'
import { administrationKeys, getSecrets } from '../../api/administration'
import { isNotSetUp } from '../../api/client'
import { userRoles, type UserRole } from '../../api/session'
import {
  addSignInMethod,
  changeSignInMethod,
  defaultGroupClaim,
  defaultNameClaim,
  defaultSessionHours,
  directoryPorts,
  getPasswordSignIn,
  getSignInMethods,
  maxSessionHours,
  maxSignInMethodIdLength,
  maxSignInMethodNameLength,
  minSessionHours,
  passwordSignInKeys,
  removeSignInMethod,
  setPasswordSignIn,
  signInMethodKeys,
  trySignInMethod,
  type DirectoryEncryption,
  type DirectoryTrial,
  type ServiceAccountTrial,
  type GroupRole,
  type PasswordSignIn,
  type SignInMethod,
  type SignInMethodDraft,
  type SignInMethodKind,
  type WhoGetsIn,
} from '../../api/signInMethods'
import { userKeys } from '../../api/users'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { PencilIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { formatMoment } from '../referenceData/values'

/** Who a method lets in, in the words of the form: what each choice is called, and what it does, for a method of each kind. */
const whoGetsInSays: Record<SignInMethodKind, { value: WhoGetsIn; title: string; says: string }[]> = {
  OpenIdConnect: [
    {
      value: 'ThoseAdded',
      title: 'Only people added under Users',
      says: 'An administrator adds each of them and gives them a role. Anyone else the provider signs in is told that nobody has added them.',
    },
    {
      value: 'Everyone',
      title: 'Everyone the provider signs in',
      says: 'Someone who comes for the first time is made a user then, as a consumer, and an administrator gives them another role afterwards. The provider is to sign in nobody but people of the organisation for this client.',
    },
    {
      value: 'ThoseWithARole',
      title: 'Whoever the provider gives a role',
      says: 'The groups someone is in at the provider say what they may do. They are made a user the first time they come, have the role their groups give each time they sign in, and are not let in once their groups give none.',
    },
  ],
  ActiveDirectory: [
    {
      value: 'ThoseAdded',
      title: 'Only people added under Users',
      says: 'An administrator adds each of them and gives them a role. Anyone else whose name and password the directory takes is told that nobody has added them.',
    },
    {
      value: 'Everyone',
      title: 'Everyone in the directory',
      says: 'Anyone whose name and password the directory takes is let in. Someone who comes for the first time is made a user then, as a consumer, and an administrator gives them another role afterwards.',
    },
    {
      value: 'ThoseWithARole',
      title: 'Whoever is in a group that gives a role',
      says: 'The groups someone is in at the directory say what they may do, and a group inside a group counts. They are made a user the first time they come, have the role their groups give each time they sign in, and are not let in once their groups give none.',
    },
  ],
}

/** Who a method lets in, in a few words, for the list. */
const whoGetsInShort: Record<WhoGetsIn, string> = {
  ThoseAdded: 'Those added under Users',
  Everyone: 'Everyone it signs in',
  ThoseWithARole: 'Whoever it gives a role',
}

const hoursSay = (hours: number) => (hours === 1 ? '1 hour' : `${hours} hours`)

/**
 * The deployment's sign-in methods: the ways of signing in besides the password AbcDw keeps,
 * each an identity provider the organisation already has. An administrator adds one, changes
 * it, stops offering it, and takes it away, says who it lets in, and can ask its provider
 * whether it answers. Whom a password is taken from is said here too, on the line of the
 * password.
 */
export function SignInMethodsCard() {
  const queryClient = useQueryClient()
  const [creating, setCreating] = useState(false)
  const [changing, setChanging] = useState<SignInMethod | null>(null)
  const [trying, setTrying] = useState<SignInMethod | null>(null)
  const [removing, setRemoving] = useState<SignInMethod | null>(null)
  const [changingPasswords, setChangingPasswords] = useState(false)
  const methods = useQuery({ queryKey: signInMethodKeys.all, queryFn: getSignInMethods })

  // Whom a password is taken from. A deployment that cannot say takes one from everyone.
  const passwords = useQuery({ queryKey: passwordSignInKeys.all, queryFn: getPasswordSignIn, retry: false })

  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: signInMethodKeys.all })
    void queryClient.invalidateQueries({ queryKey: passwordSignInKeys.all })
    // A method names a secret, and a change to who gets in signs users out.
    void queryClient.invalidateQueries({ queryKey: administrationKeys.secrets })
    void queryClient.invalidateQueries({ queryKey: userKeys.all })
  }

  if (methods.isPending) {
    return <Loading label="Loading the sign-in methods…" />
  }

  if (methods.isError) {
    return isNotSetUp(methods.error) ? (
      <div className="note" role="status">
        <p>
          Sign-in methods are kept in the database, which does not have the tables for them yet. Set it up under{' '}
          <Link to="/administration/engine">Engine</Link>, which adds them and changes nothing else. Until then
          everyone signs in with a password, as before.
        </p>
      </div>
    ) : (
      <ErrorNote error={methods.error} onRetry={() => methods.refetch()} />
    )
  }

  const { callbackUrl, serviceName, methods: all } = methods.data
  const forAdministrators = passwords.data?.administratorsOnly ?? false
  const keptOut = passwords.data?.usersKeptOut ?? []

  return (
    <div className="connections-part">
      <header className="connections-head">
        <h3>Sign-in methods</h3>
        <button type="button" className="button primary small for-administrator" onClick={() => setCreating(true)}>
          <PlusIcon />
          New method
        </button>
      </header>

      <div className="panel">
        <table className="grid plain definition connections sign-in-methods">
          <thead>
            <tr>
              <th scope="col">
                <span className="th-label">Method</span>
              </th>
              <th scope="col">
                <span className="th-label">Provider</span>
              </th>
              <th scope="col">
                <span className="th-label">Who gets in</span>
              </th>
              <th scope="col">
                <span className="th-label">Offered</span>
              </th>
              <th scope="col" className="actions">
                <span className="visually-hidden">Actions</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {/* The password is no method that is kept: it is always there, and is the way in when a provider is not. */}
            <tr>
              <td className="wrap">
                Password
                <div className="muted">The password AbcDw keeps for a user, as its hash.</div>
              </td>
              <td className="wrap">
                <span className="muted">AbcDw itself</span>
              </td>
              <td className="wrap">
                {forAdministrators ? 'Administrators only' : 'Everyone who has one'}
                {forAdministrators && keptOut.length > 0 && (
                  <div className="muted">
                    {keptOut.length === 1 ? '1 other user has' : `${keptOut.length} other users have`} a password, which is
                    not taken
                  </div>
                )}
              </td>
              <td>
                <span className="badge ok">Always</span>
              </td>
              <td className="actions">
                {passwords.data && (
                  <button
                    type="button"
                    className="icon-button for-administrator"
                    aria-label="Change who signs in with a password"
                    title="Change who signs in with a password"
                    onClick={() => setChangingPasswords(true)}
                  >
                    <PencilIcon />
                  </button>
                )}
              </td>
            </tr>
            {all.map((method) => (
              <tr key={method.id}>
                <td className="wrap">
                  {method.name}
                  <div className="mono muted">{method.id}</div>
                </td>
                <td className="wrap">
                  {method.activeDirectory ? (
                    <>
                      <span className="mono">
                        {method.activeDirectory.server}:{method.activeDirectory.port}
                      </span>
                      <div className="muted">
                        Active Directory, encrypted{' '}
                        {method.activeDirectory.encryption === 'Ldaps' ? 'from the first byte (LDAPS)' : 'once the connection is open (StartTLS)'}
                      </div>
                      <div className="muted">
                        {method.activeDirectory.trusted.length === 0
                          ? 'Its certificate is to be one the host trusts'
                          : `Trusts ${method.activeDirectory.trusted.map((each) => each.subject).join(' and ')}`}
                      </div>
                      <div className="muted">
                        {method.activeDirectory.takesPassword && 'Takes a name and a password that are typed'}
                        {method.activeDirectory.serviceAccount !== null && (
                          <>
                            {method.activeDirectory.takesPassword ? ', and the' : 'Takes the'} Windows sign-in of a PC, read as{' '}
                            <span className="mono">{method.activeDirectory.serviceAccount}</span> with the secret{' '}
                            <span className="mono">{method.secret}</span>
                          </>
                        )}
                      </div>
                    </>
                  ) : (
                    <>
                      <span className="mono">{method.openIdConnect?.authority}</span>
                      <div className="muted">
                        OpenID Connect, as client <span className="mono">{method.openIdConnect?.clientId}</span>
                        {method.secret === null ? ', with no secret' : ''}
                      </div>
                      {method.secret !== null && (
                        <div className="muted">
                          Secret <span className="mono">{method.secret}</span>
                        </div>
                      )}
                      <div className="muted">
                        Sends people back to <span className="mono">{method.callbackUrl}</span>
                      </div>
                    </>
                  )}
                </td>
                <td className="wrap">
                  {whoGetsInShort[method.whoGetsIn]}
                  {method.whoGetsIn === 'Everyone' && <div className="muted">as a consumer at first</div>}
                  {method.whoGetsIn === 'ThoseWithARole' && (
                    <ul className="group-roles-said">
                      {method.groupRoles.map((each) => (
                        <li key={each.group}>
                          <span className="mono">{each.group}</span> gives {each.role}
                        </li>
                      ))}
                    </ul>
                  )}
                  <div className="muted">
                    {method.userCount === 1 ? '1 user' : `${method.userCount} users`}, signed in for{' '}
                    {hoursSay(method.sessionHours)}
                  </div>
                </td>
                <td>
                  {method.isEnabled ? <span className="badge ok">Offered</span> : <span className="badge warn">Not offered</span>}
                </td>
                <td className="actions">
                  <button
                    type="button"
                    className="button small for-administrator"
                    aria-label={`Try sign-in method ${method.name}`}
                    title="Ask the provider whether it answers. Nobody is signed in."
                    onClick={() => setTrying(method)}
                  >
                    Try
                  </button>
                  <button
                    type="button"
                    className="icon-button for-administrator"
                    aria-label={`Change sign-in method ${method.name}`}
                    title="Change"
                    onClick={() => setChanging(method)}
                  >
                    <PencilIcon />
                  </button>
                  <button
                    type="button"
                    className="icon-button danger for-administrator"
                    aria-label={`Delete sign-in method ${method.name}`}
                    title={method.userCount > 0 ? 'Users still sign in with it' : 'Delete'}
                    disabled={method.userCount > 0}
                    onClick={() => setRemoving(method)}
                  >
                    <TrashIcon />
                  </button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      {all.length === 0 && (
        <p className="muted">
          There is no sign-in method yet, so everyone signs in with a password. A method is an identity provider that
          speaks OpenID Connect, such as Microsoft Entra ID, Okta, Google, Keycloak, or AD FS, or an Active Directory
          domain on your own network.
        </p>
      )}

      {creating && (
        <MethodDialog
          callbackUrl={callbackUrl}
          serviceName={serviceName}
          taken={all.map((method) => method.id)}
          onClose={() => setCreating(false)}
          onDone={() => {
            setCreating(false)
            refresh()
          }}
        />
      )}

      {changing && (
        <MethodDialog
          method={changing}
          callbackUrl={callbackUrl}
          serviceName={serviceName}
          taken={[]}
          onClose={() => setChanging(null)}
          onDone={() => {
            setChanging(null)
            refresh()
          }}
        />
      )}

      {trying && <TryDialog method={trying} onClose={() => setTrying(null)} />}

      {removing && (
        <RemoveMethodDialog
          method={removing}
          onClose={() => setRemoving(null)}
          onDone={() => {
            setRemoving(null)
            refresh()
          }}
        />
      )}

      {changingPasswords && passwords.data && (
        <PasswordsDialog
          passwords={passwords.data}
          offersAMethod={all.some((method) => method.isEnabled)}
          onClose={() => setChangingPasswords(false)}
          onDone={() => {
            setChangingPasswords(false)
            refresh()
          }}
        />
      )}
    </div>
  )
}

/** What an ID of a method can be: lower-case letters, digits, and underscores, after a letter. */
const idPattern = /^[a-z][a-z0-9_]*$/

interface MethodDialogProps {
  /** The method that is changed, or nothing for one that is new. */
  method?: SignInMethod
  /** The address a provider sends people back to, with `{id}` where the method's ID stands. */
  callbackUrl: string
  /** The service a domain is to have the deployment registered as, for an account that reads tickets. */
  serviceName: string
  /** The IDs that are taken, which a new method cannot have. */
  taken: string[]
  onClose: () => void
  onDone: () => void
}

/**
 * The form for a sign-in method: what it is called, what kind it is, where its provider or its
 * directory is, who it lets in, and for how long. For a provider, the secret it gave is kept
 * under Secrets and named here, so no secret is typed into this form, and the address to give
 * the provider follows the ID as it is typed, since a provider asks for it before it gives the
 * client ID. A directory is asked with what someone types where they sign in, which takes no
 * secret: only where it is, and which certificates vouch for it. One that also signs in whoever
 * is signed in to Windows reads their ticket with the password of an account of the domain,
 * which is kept under Secrets and named here like a provider's secret.
 */
function MethodDialog({ method, callbackUrl, serviceName, taken, onClose, onDone }: MethodDialogProps) {
  const formId = useId()
  const [id, setId] = useState(method?.id ?? '')
  const [name, setName] = useState(method?.name ?? '')
  const [kind, setKind] = useState<SignInMethodKind>(method?.kind ?? 'OpenIdConnect')
  const isDirectory = kind === 'ActiveDirectory'
  const [server, setServer] = useState(method?.activeDirectory?.server ?? '')
  const [encryption, setEncryption] = useState<DirectoryEncryption>(method?.activeDirectory?.encryption ?? 'Ldaps')
  const [port, setPort] = useState(
    method?.activeDirectory && method.activeDirectory.port !== directoryPorts[method.activeDirectory.encryption]
      ? String(method.activeDirectory.port)
      : '',
  )
  const [trusted, setTrusted] = useState(method?.activeDirectory?.trustedCertificates ?? '')
  const [takesPassword, setTakesPassword] = useState(method?.activeDirectory?.takesPassword ?? true)
  const [takesWindows, setTakesWindows] = useState((method?.activeDirectory?.serviceAccount ?? null) !== null)
  const [serviceAccount, setServiceAccount] = useState(method?.activeDirectory?.serviceAccount ?? '')
  const [authority, setAuthority] = useState(method?.openIdConnect?.authority ?? '')
  const [clientId, setClientId] = useState(method?.openIdConnect?.clientId ?? '')
  const [secret, setSecret] = useState(method?.secret ?? '')
  const [nameClaim, setNameClaim] = useState(method?.openIdConnect?.nameClaim ?? defaultNameClaim)
  const [whoGetsIn, setWhoGetsIn] = useState<WhoGetsIn>(method?.whoGetsIn ?? 'ThoseAdded')
  const [groupRoles, setGroupRoles] = useState<GroupRole[]>(
    method && method.groupRoles.length > 0 ? method.groupRoles : [{ group: '', role: 'Consumer' }],
  )
  const [groupClaim, setGroupClaim] = useState(method?.openIdConnect?.groupClaim ?? defaultGroupClaim)
  const [scopes, setScopes] = useState(method?.openIdConnect?.scopes ?? '')
  const [sessionHours, setSessionHours] = useState(String(method?.sessionHours ?? defaultSessionHours))
  const [isEnabled, setIsEnabled] = useState(method?.isEnabled ?? true)

  // The secrets there are to name. A deployment that cannot list them names none.
  const secrets = useQuery({ queryKey: administrationKeys.secrets, queryFn: getSecrets, retry: false })
  const secretNames = secrets.data?.secrets.map((each) => each.name) ?? []
  const namesAMissingSecret = secret !== '' && secrets.isSuccess && !secretNames.includes(secret)

  // A group that was left empty is no group, and groups matter only to a method that goes by them.
  const goesByRoles = whoGetsIn === 'ThoseWithARole'
  const given = groupRoles.map((each) => ({ group: each.group.trim(), role: each.role })).filter((each) => each.group !== '')
  const givenTwice = new Set(given.map((each) => each.group.toLowerCase())).size !== given.length
  const hours = /^\d+$/.test(sessionHours.trim()) ? Number(sessionHours) : Number.NaN
  const hoursAreRight = Number.isInteger(hours) && hours >= minSessionHours && hours <= maxSessionHours

  // The port is the one the encryption goes by unless another is typed. A key is nothing to paste here.
  const portIsRight = port.trim() === '' || (/^\d+$/.test(port.trim()) && Number(port) >= 1 && Number(port) <= 65535)
  const holdsAKey = /PRIVATE KEY/i.test(trusted)
  const openIdConnect = {
    authority: authority.trim(),
    clientId: clientId.trim(),
    nameClaim: nameClaim.trim() || defaultNameClaim,
    groupClaim: goesByRoles ? groupClaim.trim() || defaultGroupClaim : null,
    scopes: scopes.trim() === '' ? null : scopes.trim(),
  }

  const draft: SignInMethodDraft = {
    id: id.trim(),
    name: name.trim(),
    kind,
    isEnabled,
    // A directory names a secret only for the account that reads tickets.
    secret: secret === '' || (isDirectory && !takesWindows) ? null : secret,
    openIdConnect: isDirectory ? null : openIdConnect,
    activeDirectory: isDirectory
      ? {
          server: server.trim(),
          port: port.trim() === '' || !portIsRight ? null : Number(port),
          encryption,
          trustedCertificates: trusted.trim() === '' ? null : trusted.trim(),
          takesPassword,
          serviceAccount: takesWindows ? serviceAccount.trim() : null,
        }
      : null,
    whoGetsIn,
    groupRoles: goesByRoles ? given : [],
    sessionHours: hours,
  }
  const saving = useMutation({
    mutationFn: () => (method ? changeSignInMethod(draft) : addSignInMethod(draft)),
    onSuccess: onDone,
  })

  const isTaken = method === undefined && taken.includes(draft.id)
  const idIsOne = idPattern.test(draft.id)
  const ready =
    idIsOne &&
    !isTaken &&
    draft.name !== '' &&
    (isDirectory
      ? server.trim() !== '' &&
        portIsRight &&
        !holdsAKey &&
        (takesPassword || takesWindows) &&
        (!takesWindows || (serviceAccount.trim() !== '' && secret !== ''))
      : openIdConnect.authority !== '' && openIdConnect.clientId !== '') &&
    hoursAreRight &&
    (!goesByRoles || (given.length > 0 && !givenTwice))

  // Who came in through it is signed out when it lets in others than before, so that is said before it is done.
  const usersThere = method?.userCount ?? 0
  const letsInOthers =
    method !== undefined &&
    usersThere > 0 &&
    (whoGetsIn !== method.whoGetsIn ||
      (goesByRoles &&
        (JSON.stringify(given) !== JSON.stringify(method.groupRoles) ||
          (!isDirectory && openIdConnect.groupClaim !== method.openIdConnect?.groupClaim))))

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (ready && !saving.isPending) {
      saving.mutate()
    }
  }

  return (
    <Dialog title={method ? `Change sign-in method ${method.name}` : 'New sign-in method'} onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          {method === undefined && (
            <fieldset className="import-modes">
              <legend>Kind</legend>
              <label className="import-mode">
                <input type="radio" name={`${formId}-kind`} checked={!isDirectory} onChange={() => setKind('OpenIdConnect')} />
                <span>
                  <strong>An identity provider</strong>
                  <span className="field-hint">
                    One that speaks OpenID Connect, such as Microsoft Entra ID, Okta, Google, Keycloak, or AD FS. People sign
                    in on the provider's own page, and AbcDw never sees their password.
                  </span>
                </span>
              </label>
              <label className="import-mode">
                <input type="radio" name={`${formId}-kind`} checked={isDirectory} onChange={() => setKind('ActiveDirectory')} />
                <span>
                  <strong>An Active Directory domain</strong>
                  <span className="field-hint">
                    A Windows domain on your own network. People type the name and the password they sign in to Windows
                    with here, and AbcDw asks a domain controller whether they are right: the password passes through
                    AbcDw, and is never kept. Or they type nothing, on a PC that is signed in to the domain.
                  </span>
                </span>
              </label>
            </fieldset>
          )}

          {method === undefined && (
            <div className="field">
              <label htmlFor={`${formId}-id`}>ID</label>
              <input
                id={`${formId}-id`}
                type="text"
                className="mono"
                value={id}
                maxLength={maxSignInMethodIdLength}
                autoFocus
                autoComplete="off"
                autoCapitalize="none"
                spellCheck={false}
                aria-describedby={`${formId}-id-hint`}
                onChange={(event) => setId(event.target.value)}
              />
              <p className="field-hint" id={`${formId}-id-hint`}>
                Lower-case letters, digits, and underscores, after a letter, such as <span className="mono">contoso</span>.
                It is part of the address people sign in at, so it cannot be changed later.
              </p>
              {draft.id !== '' && !idIsOne && <p className="field-error">That cannot be an ID.</p>}
              {isTaken && <p className="field-error">There is a sign-in method of that ID already.</p>}
            </div>
          )}

          <div className="field">
            <label htmlFor={`${formId}-name`}>Name</label>
            <input
              id={`${formId}-name`}
              type="text"
              value={name}
              maxLength={maxSignInMethodNameLength}
              autoFocus={method !== undefined}
              autoComplete="off"
              aria-describedby={`${formId}-name-hint`}
              onChange={(event) => setName(event.target.value)}
            />
            <p className="field-hint" id={`${formId}-name-hint`}>
              What people read where they sign in: “Sign in with {draft.name === '' ? 'Contoso' : draft.name}”.
            </p>
          </div>

          {!isDirectory && (
            <>
              <div className="field">
                <label htmlFor={`${formId}-authority`}>Provider address</label>
                <input
                  id={`${formId}-authority`}
                  type="text"
                  inputMode="url"
                  className="mono"
                  value={authority}
                  placeholder="https://sso.example.com/realms/main"
                  autoComplete="off"
                  spellCheck={false}
                  aria-describedby={`${formId}-authority-hint`}
                  onChange={(event) => setAuthority(event.target.value)}
                />
                <p className="field-hint" id={`${formId}-authority-hint`}>
                  The https address the provider is known by, which it calls its issuer. For Microsoft Entra ID that is{' '}
                  <span className="mono">https://login.microsoftonline.com/</span>, the ID of the tenant, and{' '}
                  <span className="mono">/v2.0</span>.
                </p>
              </div>

              <div className="field">
                <label htmlFor={`${formId}-callback`}>Address to give the provider</label>
                <CopyableValue id={`${formId}-callback`} value={callbackUrl.replace('{id}', idIsOne ? draft.id : '{id}')} />
                <p className="field-hint">
                  Where the provider sends people back to once they have signed in. A provider asks for it when this
                  deployment is registered there, as its redirect URI, and gives the client ID in return.
                </p>
              </div>

              <div className="field">
                <label htmlFor={`${formId}-client`}>Client ID</label>
                <input
                  id={`${formId}-client`}
                  type="text"
                  className="mono"
                  value={clientId}
                  autoComplete="off"
                  spellCheck={false}
                  aria-describedby={`${formId}-client-hint`}
                  onChange={(event) => setClientId(event.target.value)}
                />
                <p className="field-hint" id={`${formId}-client-hint`}>
                  The ID the provider gave this deployment when it was registered there.
                </p>
              </div>

              <div className="field">
                <label htmlFor={`${formId}-secret`}>
                  <span>Client secret</span>
                  <span className="field-kind">Optional</span>
                </label>
                <select
                  id={`${formId}-secret`}
                  value={secret}
                  aria-describedby={`${formId}-secret-hint`}
                  onChange={(event) => setSecret(event.target.value)}
                >
                  <option value="">None</option>
                  {namesAMissingSecret && <option value={secret}>{secret} (not there)</option>}
                  {secretNames.map((each) => (
                    <option key={each} value={each}>
                      {each}
                    </option>
                  ))}
                </select>
                <p className="field-hint" id={`${formId}-secret-hint`}>
                  The secret the provider gave with the client ID is kept under{' '}
                  <Link to="/administration/secrets">Secrets</Link> and named here, so it is never typed into this form.
                  Most providers give one.
                </p>
              </div>

              <div className="field">
                <label htmlFor={`${formId}-claim`}>Claim that names someone</label>
                <input
                  id={`${formId}-claim`}
                  type="text"
                  className="mono"
                  value={nameClaim}
                  autoComplete="off"
                  spellCheck={false}
                  aria-describedby={`${formId}-claim-hint`}
                  onChange={(event) => setNameClaim(event.target.value)}
                />
                <p className="field-hint" id={`${formId}-claim-hint`}>
                  Where the provider's proof says what it calls whoever signed in, by which a user is told the first time
                  they come. Most providers say it in <span className="mono">{defaultNameClaim}</span>, and Google in{' '}
                  <span className="mono">email</span>.
                </p>
              </div>
            </>
          )}

          {isDirectory && (
            <>
              <div className="field">
                <label htmlFor={`${formId}-server`}>Domain controller</label>
                <input
                  id={`${formId}-server`}
                  type="text"
                  className="mono"
                  value={server}
                  placeholder="dc1.contoso.local"
                  autoComplete="off"
                  spellCheck={false}
                  aria-describedby={`${formId}-server-hint`}
                  onChange={(event) => setServer(event.target.value)}
                />
                <p className="field-hint" id={`${formId}-server-hint`}>
                  The name of a domain controller, or of the domain when that leads to its controllers. It is the name
                  the controller's certificate has to be good for.
                </p>
              </div>

              <div className="field-row even">
                <div className="field">
                  <label htmlFor={`${formId}-encryption`}>Encrypted</label>
                  <select
                    id={`${formId}-encryption`}
                    value={encryption}
                    onChange={(event) => setEncryption(event.target.value as DirectoryEncryption)}
                  >
                    <option value="Ldaps">From the first byte (LDAPS)</option>
                    <option value="StartTls">Once the connection is open (StartTLS)</option>
                  </select>
                </div>
                <div className="field">
                  <label htmlFor={`${formId}-port`}>
                    <span>Port</span>
                    <span className="field-kind">Optional</span>
                  </label>
                  <input
                    id={`${formId}-port`}
                    type="text"
                    inputMode="numeric"
                    className="mono"
                    value={port}
                    placeholder={String(directoryPorts[encryption])}
                    maxLength={5}
                    autoComplete="off"
                    onChange={(event) => setPort(event.target.value)}
                  />
                </div>
              </div>
              <p className="field-hint after-row">
                A password goes over the connection, so it is always encrypted: a directory is never asked in the clear.
              </p>
              {!portIsRight && <p className="field-error">A port is a number from 1 to 65535.</p>}

              <div className="field">
                <label htmlFor={`${formId}-trusted`}>
                  <span>Certificates to trust</span>
                  <span className="field-kind">Optional</span>
                </label>
                <textarea
                  id={`${formId}-trusted`}
                  className="mono"
                  rows={5}
                  value={trusted}
                  placeholder="-----BEGIN CERTIFICATE-----"
                  spellCheck={false}
                  aria-describedby={`${formId}-trusted-hint`}
                  onChange={(event) => setTrusted(event.target.value)}
                />
                <p className="field-hint" id={`${formId}-trusted-hint`}>
                  What vouches for the controller's certificate, as PEM text: the certificate of the authority that issued
                  it, or the controller's own certificate, which is then taken whatever name it is good for. Left empty,
                  the host's own list of authorities does. Try shows the certificate a controller presents. A certificate
                  is no secret, and a private key is never to be pasted here.
                </p>
                {holdsAKey && <p className="field-error">That holds a private key. Give the certificates alone.</p>}
              </div>

              <fieldset className="import-modes">
                <legend>How people sign in</legend>
                <label className="import-mode">
                  <input type="checkbox" checked={takesPassword} onChange={(event) => setTakesPassword(event.target.checked)} />
                  <span>
                    <strong>With a name and a password they type here</strong>
                    <span className="field-hint">
                      The ones they sign in to Windows with. It works from any device. The password is shown to the domain
                      controller, and is never kept.
                    </span>
                  </span>
                </label>
                <label className="import-mode">
                  <input type="checkbox" checked={takesWindows} onChange={(event) => setTakesWindows(event.target.checked)} />
                  <span>
                    <strong>With the Windows sign-in of their PC</strong>
                    <span className="field-hint">
                      Nothing is typed: on a PC that is signed in to the domain, the browser shows the domain's word for
                      who is signed in. No password of theirs comes near AbcDw. It takes an account of the domain, and
                      browsers that are set to trust this address with their sign-in.
                    </span>
                  </span>
                </label>
                {!takesPassword && !takesWindows && <p className="field-error">A method takes at least one of the two.</p>}
              </fieldset>

              {takesWindows && (
                <>
                  <div className="field">
                    <label htmlFor={`${formId}-service-account`}>Account that reads tickets</label>
                    <input
                      id={`${formId}-service-account`}
                      type="text"
                      className="mono"
                      value={serviceAccount}
                      placeholder="svc-abcdw"
                      maxLength={256}
                      autoComplete="off"
                      autoCapitalize="none"
                      spellCheck={false}
                      aria-describedby={`${formId}-service-account-hint`}
                      onChange={(event) => setServiceAccount(event.target.value)}
                    />
                    <p className="field-hint" id={`${formId}-service-account-hint`}>
                      An account of the domain that is for this alone, and needs no rights of its own. The domain gives a
                      browser a ticket that only this account's password opens, and AbcDw asks the directory as this
                      account about whoever the ticket is for.
                    </p>
                  </div>

                  <div className="field">
                    <label htmlFor={`${formId}-service-secret`}>Password of that account</label>
                    <select
                      id={`${formId}-service-secret`}
                      value={secret}
                      aria-describedby={`${formId}-service-secret-hint`}
                      onChange={(event) => setSecret(event.target.value)}
                    >
                      <option value="">Choose a secret</option>
                      {namesAMissingSecret && <option value={secret}>{secret} (not there)</option>}
                      {secretNames.map((each) => (
                        <option key={each} value={each}>
                          {each}
                        </option>
                      ))}
                    </select>
                    <p className="field-hint" id={`${formId}-service-secret-hint`}>
                      The account's password is kept under <Link to="/administration/secrets">Secrets</Link> and named
                      here, so it is never typed into this form. It is to be long and random: whoever knows it could come
                      in here as anyone. When the account is given another password, the secret is given it too.
                    </p>
                  </div>

                  <div className="field">
                    <label htmlFor={`${formId}-service-name`}>Service to register for the account</label>
                    <CopyableValue id={`${formId}-service-name`} value={serviceName} />
                    <p className="field-hint">
                      What a browser asks the domain for a ticket for: <span className="mono">HTTP/</span> and the name
                      people reach this deployment by. Whoever runs the domain registers it for the account once, with{' '}
                      <span className="mono">
                        setspn -S {serviceName} {serviceAccount.trim() === '' ? 'svc-abcdw' : serviceAccount.trim()}
                      </span>
                      , sets the account to take tickets encrypted with AES, and then sets its password again. Try says
                      whether the domain has all of that.
                    </p>
                  </div>
                </>
              )}
            </>
          )}

          <fieldset className="import-modes who-gets-in">
            <legend>Who gets in</legend>
            {whoGetsInSays[kind].map((each) => (
              <label key={each.value} className="import-mode">
                <input
                  type="radio"
                  name={`${formId}-who`}
                  checked={whoGetsIn === each.value}
                  onChange={() => setWhoGetsIn(each.value)}
                />
                <span>
                  <strong>{each.title}</strong>
                  <span className="field-hint">{each.says}</span>
                </span>
              </label>
            ))}
            {letsInOthers && (
              <p className="field-hint">
                {usersThere === 1 ? 'The user who signs in with it is' : `The ${usersThere} users who sign in with it are`}{' '}
                signed out by this change, and sign in again. If you sign in with it yourself, you stay signed in.
              </p>
            )}
          </fieldset>

          {goesByRoles && (
            <>
              <GroupRolesField id={`${formId}-groups`} kind={kind} value={groupRoles} onChange={setGroupRoles} />
              {givenTwice && <p className="field-error">A group is named more than once. A group gives one role.</p>}
            </>
          )}

          {goesByRoles && !isDirectory && (
            <>
              <div className="field">
                <label htmlFor={`${formId}-group-claim`}>Claim that names the groups</label>
                <input
                  id={`${formId}-group-claim`}
                  type="text"
                  className="mono"
                  value={groupClaim}
                  autoComplete="off"
                  spellCheck={false}
                  aria-describedby={`${formId}-group-claim-hint`}
                  onChange={(event) => setGroupClaim(event.target.value)}
                />
                <p className="field-hint" id={`${formId}-group-claim-hint`}>
                  Where the provider says which groups whoever signed in is in. Most providers say it in{' '}
                  <span className="mono">{defaultGroupClaim}</span> once they are set up to, and Microsoft Entra ID says
                  the roles of an application in <span className="mono">roles</span>.
                </p>
              </div>
            </>
          )}

          {!isDirectory && (
            <div className="field">
              <label htmlFor={`${formId}-scopes`}>
                <span>Other scopes to ask for</span>
                <span className="field-kind">Optional</span>
              </label>
              <input
                id={`${formId}-scopes`}
                type="text"
                className="mono"
                value={scopes}
                autoComplete="off"
                spellCheck={false}
                aria-describedby={`${formId}-scopes-hint`}
                onChange={(event) => setScopes(event.target.value)}
              />
              <p className="field-hint" id={`${formId}-scopes-hint`}>
                The provider is always asked for <span className="mono">openid profile email</span>. Some say which groups
                someone is in only when they are also asked for a scope such as <span className="mono">groups</span>. With a
                blank between them.
              </p>
            </div>
          )}

          <div className="field">
            <label htmlFor={`${formId}-hours`}>Hours someone stays signed in</label>
            <input
              id={`${formId}-hours`}
              type="text"
              inputMode="numeric"
              className="hours"
              value={sessionHours}
              maxLength={3}
              autoComplete="off"
              aria-describedby={`${formId}-hours-hint`}
              onChange={(event) => setSessionHours(event.target.value)}
            />
            <p className="field-hint" id={`${formId}-hours-hint`}>
              After that they sign in again, which is when this deployment hears that they are no longer vouched for,
              or are given another role. From {minSessionHours} to {maxSessionHours}.
            </p>
            {!hoursAreRight && (
              <p className="field-error">
                A whole number of hours from {minSessionHours} to {maxSessionHours}.
              </p>
            )}
          </div>

          <div className="field">
            <label className="check-field" htmlFor={`${formId}-enabled`}>
              <input
                id={`${formId}-enabled`}
                type="checkbox"
                checked={isEnabled}
                onChange={(event) => setIsEnabled(event.target.checked)}
              />
              <span>Offered to people who sign in</span>
            </label>
            <p className="field-hint">
              A method that is not offered is kept, and nobody signs in with it. Whoever came in through it is signed
              out when it stops being offered.
            </p>
          </div>

          {saving.isError && <ErrorNote error={saving.error} />}
        </div>
        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={!ready || saving.isPending}>
            {method ? 'Change method' : 'Add method'}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}

/**
 * The groups of a provider that give a role, each on a line with the role it gives. A line that
 * is left empty is no group.
 */
function GroupRolesField({
  id,
  kind,
  value,
  onChange,
}: {
  id: string
  kind: SignInMethodKind
  value: GroupRole[]
  onChange: (value: GroupRole[]) => void
}) {
  const isDirectory = kind === 'ActiveDirectory'
  const change = (index: number, part: Partial<GroupRole>) =>
    onChange(value.map((each, at) => (at === index ? { ...each, ...part } : each)))

  return (
    <div className="field" role="group" aria-labelledby={`${id}-label`}>
      <span className="field-label" id={`${id}-label`}>
        {isDirectory ? 'Groups in the directory, and the role each gives' : 'Groups at the provider, and the role each gives'}
      </span>
      {value.map((each, index) => (
        <div key={index} className="group-role">
          <input
            type="text"
            className="mono"
            value={each.group}
            placeholder={isDirectory ? 'AbcDw Engineers' : 'abcdw-engineers'}
            aria-label={`Group ${index + 1}`}
            autoComplete="off"
            spellCheck={false}
            onChange={(event) => change(index, { group: event.target.value })}
          />
          <select
            value={each.role}
            aria-label={`Role of group ${index + 1}`}
            onChange={(event) => change(index, { role: event.target.value as UserRole })}
          >
            {userRoles.map((role) => (
              <option key={role} value={role}>
                {role}
              </option>
            ))}
          </select>
          <button
            type="button"
            className="icon-button"
            aria-label={`Leave group ${index + 1} out`}
            title="Leave out"
            disabled={value.length === 1}
            onClick={() => onChange(value.filter((_, at) => at !== index))}
          >
            <TrashIcon />
          </button>
        </div>
      ))}
      <button type="button" className="button small" onClick={() => onChange([...value, { group: '', role: 'Consumer' }])}>
        <PlusIcon />
        Another group
      </button>
      <p className="field-hint">
        {isDirectory
          ? 'Each group by its name in the directory, such as AbcDw Engineers, or by where it is there, as a distinguished name. '
          : 'Each group as the provider names it where it says which groups someone is in: a name, a path, or an ID. '}
        Someone in several of them has the highest of their roles, and someone in none is not let in. Capitals do not
        matter.
      </p>
    </div>
  )
}

/** A value that is read and copied, not typed: shown as it is, with a button that copies it. */
function CopyableValue({ id, value }: { id: string; value: string }) {
  const [copied, setCopied] = useState(false)

  const copy = () => {
    void navigator.clipboard?.writeText(value).then(() => {
      setCopied(true)
      window.setTimeout(() => setCopied(false), 2000)
    })
  }

  return (
    <div className="field-row">
      <input id={id} type="text" className="mono" value={value} readOnly onFocus={(event) => event.target.select()} />
      <button type="button" className="button" onClick={copy}>
        {copied ? 'Copied' : 'Copy'}
      </button>
    </div>
  )
}

/**
 * Asks the provider of a method what it says of itself, and shows it. Nobody is signed in,
 * so this says that the address is a provider's and that it answers, not that the client ID
 * and the secret are the ones the provider gave.
 */
function TryDialog({ method, onClose }: { method: SignInMethod; onClose: () => void }) {
  const trial = useQuery({
    queryKey: [...signInMethodKeys.all, 'try', method.id],
    queryFn: () => trySignInMethod(method.id),
    retry: false,
    gcTime: 0,
  })

  return (
    <Dialog title={`Try sign-in method ${method.name}`} onClose={onClose}>
      <div className="dialog-body">
        {trial.isPending && (
          <Loading label={`Asking ${method.openIdConnect?.authority ?? method.activeDirectory?.server ?? 'the provider'}…`} />
        )}
        {trial.isError && <ErrorNote error={trial.error} onRetry={() => trial.refetch()} />}
        {trial.data?.directory && (
          <DirectoryAnswer directory={trial.data.directory} method={method} secretIsMissing={trial.data.secretIsMissing} />
        )}
        {trial.data && !trial.data.directory && (
          <>
            <div className="note ok" role="status">
              <p>The provider answered.</p>
            </div>
            <dl className="values">
              <dt>It calls itself</dt>
              <dd className="mono">{trial.data.issuer}</dd>
              <dt>People sign in at</dt>
              <dd className="mono">{trial.data.authorizationEndpoint}</dd>
              <dt>The host has its proof from</dt>
              <dd className="mono">{trial.data.tokenEndpoint}</dd>
            </dl>
            {trial.data.secretIsMissing && (
              <div className="note warning" role="alert">
                <p>
                  The method names the secret <span className="mono">{method.secret}</span>, which this deployment
                  does not have. The provider would refuse the host when someone signs in. Keep the secret under{' '}
                  <Link to="/administration/secrets">Secrets</Link>.
                </p>
              </div>
            )}
            <p className="muted">
              Nobody was signed in. Whether the client ID and the secret are the ones the provider gave, and whether it
              names someone's groups, shows when someone signs in with the method. The host's log says why when that
              does not work.
            </p>
          </>
        )}
      </div>
      <footer className="dialog-footer">
        <button type="button" className="button" onClick={onClose}>
          Close
        </button>
      </footer>
    </Dialog>
  )
}

/**
 * What a directory said of itself, and the certificate it presented: whether something vouches
 * for it, and when nothing does, the certificate itself, for whoever sets the method up to
 * compare and to give the method.
 */
function DirectoryAnswer({
  directory,
  method,
  secretIsMissing,
}: {
  directory: DirectoryTrial
  method: SignInMethod
  secretIsMissing: boolean
}) {
  const id = useId()
  const [copied, setCopied] = useState(false)

  const copy = () => {
    void navigator.clipboard?.writeText(directory.certificatePem).then(() => {
      setCopied(true)
      window.setTimeout(() => setCopied(false), 2000)
    })
  }

  return (
    <>
      <div className="note ok" role="status">
        <p>The directory answered.</p>
      </div>
      <dl className="values">
        <dt>It keeps the domain</dt>
        <dd className="mono">{directory.domain}</dd>
        {directory.domainController !== null && (
          <>
            <dt>The controller that answered</dt>
            <dd className="mono">{directory.domainController}</dd>
          </>
        )}
        <dt>Its certificate is of</dt>
        <dd className="mono">{directory.certificateSubject}</dd>
        <dt>Issued by</dt>
        <dd className="mono">{directory.certificateIssuer}</dd>
        <dt>Good until</dt>
        <dd>{formatMoment(directory.certificateExpiresAt)}</dd>
        <dt>Fingerprint (SHA-256)</dt>
        <dd className="mono fingerprint">{directory.certificateSha256}</dd>
      </dl>
      {directory.isTrusted ? (
        <p className="muted">
          Something vouches for that certificate, so the directory can be shown a name and a password. Nobody was
          signed in, and the directory was shown nothing but the question. Whether the groups are named as the
          directory names them shows when someone signs in: the host's log says which of them the directory does not
          have.
        </p>
      ) : (
        <>
          <div className="note warning" role="alert">
            <p>
              Nobody can sign in with the method yet. Nothing vouches for the certificate the directory presented:{' '}
              {directory.whyNotTrusted}.
            </p>
          </div>
          <p className="muted">
            Give the method the certificate of the authority that issued it, under Certificates to trust. Or give it
            this certificate itself, once its fingerprint is the one whoever runs the directory says the controller
            has: until then it could be anyone's.
          </p>
          <div className="field">
            <label htmlFor={`${id}-pem`}>The certificate it presented</label>
            <textarea id={`${id}-pem`} className="mono" rows={6} value={directory.certificatePem} readOnly />
            <button type="button" className="button small" onClick={copy}>
              {copied ? 'Copied' : 'Copy'}
            </button>
          </div>
        </>
      )}
      {method.activeDirectory?.serviceAccount != null && (
        <ServiceAccountAnswer
          account={directory.serviceAccount}
          named={method.activeDirectory.serviceAccount}
          secret={method.secret}
          secretIsMissing={secretIsMissing}
          isTrusted={directory.isTrusted}
        />
      )}
    </>
  )
}

interface ServiceAccountAnswerProps {
  /** What the directory has of the account, or null when it was not asked. */
  account: ServiceAccountTrial | null
  /** The account as the method names it. */
  named: string
  /** The secret the method names for the account's password. */
  secret: string | null
  /** Whether the deployment lacks that secret. */
  secretIsMissing: boolean
  /** Whether something vouches for the directory's certificate, without which no password is shown to it. */
  isTrusted: boolean
}

/**
 * What the directory has of the account that reads tickets, for a method that takes the Windows
 * sign-in of a PC: whether it takes the account with its password, whether it has this address
 * registered as a service of it, and whether the account takes tickets in AES. Each is something
 * whoever runs the domain puts right, so each is said with what to do.
 */
function ServiceAccountAnswer({ account, named, secret, secretIsMissing, isTrusted }: ServiceAccountAnswerProps) {
  if (account === null) {
    return (
      <div className="note warning" role="alert">
        <p>
          The Windows sign-in of a PC was not tried.{' '}
          {secretIsMissing ? (
            <>
              The method names the secret <span className="mono">{secret}</span> for the password of{' '}
              <span className="mono">{named}</span>, which this deployment does not have. Keep it under{' '}
              <Link to="/administration/secrets">Secrets</Link>.
            </>
          ) : isTrusted ? (
            <>The directory was not asked about the account that reads tickets.</>
          ) : (
            <>
              The password of <span className="mono">{named}</span> is shown to no directory whose certificate nothing
              vouches for.
            </>
          )}
        </p>
      </div>
    )
  }

  const allIsThere = account.isTaken && account.isRegistered && account.takesAes
  return (
    <>
      <h3>The Windows sign-in of a PC</h3>
      <dl className="values">
        <dt>Account that reads tickets</dt>
        <dd className="mono">{account.account}</dd>
        <dt>The directory takes it</dt>
        <dd>{account.isTaken ? 'Yes, with the password the secret holds' : 'No'}</dd>
        {account.isTaken && (
          <>
            <dt>Registered for the services</dt>
            <dd className="mono">{account.services.length === 0 ? 'none' : account.services.join(', ')}</dd>
            <dt>Takes tickets in AES</dt>
            <dd>{account.takesAes ? 'Yes' : 'Not said on the account'}</dd>
          </>
        )}
      </dl>
      {!account.isTaken && (
        <div className="note warning" role="alert">
          <p>
            Nobody can come in with the Windows sign-in of a PC yet. The directory does not take{' '}
            <span className="mono">{named}</span> with the password the secret <span className="mono">{secret}</span>{' '}
            holds: the secret holds another password than the account has now, or the account is disabled or held
            back there.
          </p>
        </div>
      )}
      {account.isTaken && !account.isRegistered && (
        <div className="note warning" role="alert">
          <p>
            Nobody can come in with the Windows sign-in of a PC from this address yet. The domain does not have{' '}
            <span className="mono">{account.serviceName}</span> registered as a service of the account, so a browser gets
            no ticket for it. Whoever runs the domain registers it with{' '}
            <span className="mono">
              setspn -S {account.serviceName} {account.account}
            </span>
            .
          </p>
        </div>
      )}
      {account.isTaken && !account.takesAes && (
        <div className="note warning" role="alert">
          <p>
            The account does not say that it takes tickets encrypted with AES, which are the ones AbcDw reads. Unless
            the domain gives every account those, whoever runs it ticks “This account supports Kerberos AES 256 bit
            encryption” on the account, and then sets its password again.
          </p>
        </div>
      )}
      {allIsThere && (
        <p className="muted">
          The domain has what it takes: a browser on a PC of the domain gets a ticket for this address, encrypted for
          the account. Whether a browser sends it shows when someone signs in, since a browser sends its ticket only
          to an address it is set to trust with that. The host's log says why when a ticket is not taken.
        </p>
      )}
    </>
  )
}

function RemoveMethodDialog({ method, onClose, onDone }: { method: SignInMethod; onClose: () => void; onDone: () => void }) {
  const removing = useMutation({ mutationFn: () => removeSignInMethod(method.id), onSuccess: onDone })

  return (
    <Dialog title={`Delete sign-in method ${method.name}`} onClose={onClose}>
      <div className="dialog-body">
        <p>
          Nobody signs in with <strong>{method.name}</strong> any more, and it is no longer shown where people sign in.
          No user signs in with it now.
        </p>
        <p className="muted">To stop offering it for a while, change it so that it is not offered.</p>
        {removing.isError && <ErrorNote error={removing.error} />}
      </div>
      <footer className="dialog-footer">
        <button type="button" className="button" onClick={onClose}>
          Cancel
        </button>
        <button type="button" className="button danger solid" disabled={removing.isPending} onClick={() => removing.mutate()}>
          Delete method
        </button>
      </footer>
    </Dialog>
  )
}

interface PasswordsDialogProps {
  /** Whom a password is taken from now, and who has one that is no administrator's. */
  passwords: PasswordSignIn
  /** Whether a sign-in method is offered, which is how everyone else gets in once passwords are for administrators. */
  offersAMethod: boolean
  onClose: () => void
  onDone: () => void
}

/**
 * Says whom the password AbcDw keeps is taken from: everyone who has one, or administrators
 * alone, once everyone else has a sign-in method to come in through. Who that keeps out is said
 * before it is done.
 */
function PasswordsDialog({ passwords, offersAMethod, onClose, onDone }: PasswordsDialogProps) {
  const formId = useId()
  const [administratorsOnly, setAdministratorsOnly] = useState(passwords.administratorsOnly)
  const saving = useMutation({ mutationFn: () => setPasswordSignIn(administratorsOnly), onSuccess: onDone })
  const changed = administratorsOnly !== passwords.administratorsOnly
  const keptOut = passwords.usersKeptOut

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (changed && !saving.isPending) {
      saving.mutate()
    }
  }

  return (
    <Dialog title="Who signs in with a password" onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <fieldset className="import-modes">
            <legend>A password is taken from</legend>
            <label className="import-mode">
              <input
                type="radio"
                name={`${formId}-from`}
                checked={!administratorsOnly}
                onChange={() => setAdministratorsOnly(false)}
              />
              <span>
                <strong>Everyone who has one</strong>
                <span className="field-hint">Whoever an administrator gave a password signs in with it.</span>
              </span>
            </label>
            <label className="import-mode">
              <input
                type="radio"
                name={`${formId}-from`}
                checked={administratorsOnly}
                onChange={() => setAdministratorsOnly(true)}
              />
              <span>
                <strong>Administrators only</strong>
                <span className="field-hint">
                  Everyone else signs in with a sign-in method, so that someone the provider no longer vouches for no
                  longer gets in here either. An administrator's password still works, which is the way in when a
                  provider does not answer.
                </span>
              </span>
            </label>
          </fieldset>

          {administratorsOnly && keptOut.length > 0 && (
            <div className="note warning" role="status">
              <p>
                {keptOut.length === 1 ? (
                  <>
                    <span className="mono">{keptOut[0]}</span> has a password and is no administrator. They are signed
                    out, and cannot sign in
                  </>
                ) : (
                  <>
                    {keptOut.length} users have a password and are no administrators:{' '}
                    <span className="mono">{keptOut.join(', ')}</span>. They are signed out, and cannot sign in
                  </>
                )}{' '}
                until they are given a sign-in method, or passwords are for everyone again.{' '}
                {keptOut.length === 1 ? 'Their password is kept.' : 'Their passwords are kept.'}
              </p>
            </div>
          )}
          {administratorsOnly && !offersAMethod && (
            <div className="note warning" role="status">
              <p>No sign-in method is offered, so nobody but administrators could sign in.</p>
            </div>
          )}

          {saving.isError && <ErrorNote error={saving.error} />}
        </div>
        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={!changed || saving.isPending}>
            Save
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
