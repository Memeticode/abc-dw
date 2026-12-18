import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useId, useState, type FormEvent, type ReactNode } from 'react'
import { ApiError } from '../api/client'
import {
  changePassword,
  forgetSignInProblem,
  getSession,
  isChosenPassword,
  maxPasswordLength,
  maxUserNameLength,
  readSignInProblem,
  sessionKeys,
  setUp,
  signIn,
  signInMethodAddress,
  windowsSignInAddress,
  signInProblemOf,
  signInWithMethod,
  signOut,
  type OfferedSignInMethod,
  type Session,
  type SignInProblem,
} from '../api/session'
import { ErrorNote, Loading } from '../components/Feedback'
import { applicationName } from './environment'
import { NewPasswordFields } from './NewPasswordFields'
import { SessionContext } from './session'

/**
 * Lets someone into the application once they are signed in, and shows what stands before
 * that until they are: making the deployment's first administrator, signing in, or choosing a
 * password of their own. Nothing of the application is shown, or asked of the server, to
 * someone who is not signed in.
 */
export function SessionGate({ children }: { children: ReactNode }) {
  const session = useQuery({
    queryKey: sessionKeys.session,
    queryFn: getSession,
    // An answer of the server is the answer. Only a server that gave none is asked again.
    retry: (failures, error) => failures < 2 && !(error instanceof ApiError && error.status !== 0),
  })

  if (session.isPending) {
    return (
      <Before title="Starting">
        <Loading />
      </Before>
    )
  }

  if (session.isError) {
    return (
      <Before title={`${applicationName} cannot be used right now`}>
        <ErrorNote error={session.error} onRetry={() => session.refetch()} />
      </Before>
    )
  }

  if (session.data.needsSetup) {
    return <SetUp />
  }

  if (session.data.user === null) {
    return <SignIn methods={session.data.methods} forAdministrators={session.data.passwordsAreForAdministrators} />
  }

  if (session.data.user.mustChangePassword) {
    return <ChooseAPassword name={session.data.user.name} />
  }

  return <SessionContext.Provider value={session.data.user}>{children}</SessionContext.Provider>
}

/** What is shown before anyone is let in: one box in the middle of the window, under the name of the application. */
function Before({ title, children }: { title: string; children: ReactNode }) {
  useEffect(() => {
    document.title = `${title} · ${applicationName}`
  }, [title])

  return (
    <main className="gate">
      <div className="gate-box">
        <p className="gate-brand">{applicationName}</p>
        <h1>{title}</h1>
        {children}
      </div>
    </main>
  )
}

/**
 * Takes the answer of signing in as who is signed in from now on. What the pages had read
 * for whoever was signed in before is thrown away, so nobody is shown what another could see.
 */
function useSignedIn() {
  const queryClient = useQueryClient()
  return (session: Session) => {
    queryClient.removeQueries({ predicate: (query) => query.queryKey[0] !== sessionKeys.session[0] })
    queryClient.setQueryData(sessionKeys.session, session)
  }
}

/** Why signing in with a sign-in method did not work, in words for whoever tried. */
function sayOf({ code, method, name }: SignInProblem): string {
  const at = method ?? 'the provider'
  const as = name === null ? '' : ` as ${name}`
  switch (code) {
    case 'not-added':
      return `You signed in at ${at}${as}, but nobody has added you to this deployment. Ask an administrator to add a user who signs in with ${at} under that name.`
    case 'may-not-sign-in':
      return `You signed in at ${at}${as}, and are kept from signing in here. An administrator can let you in again.`
    case 'another-person':
      return `Someone signed in here from ${at}${as} before, and ${at} does not know you as them. If that was you, an administrator can say again how you sign in.`
    case 'no-role':
      return `You signed in at ${at}${as}, but ${at} has you in none of the groups that are let in here. Whoever looks after ${at} can put you in one.`
    case 'name-taken':
      return `You signed in at ${at}${as}, and there is a user of that name here already who signs in another way. An administrator can have that user sign in with ${at}, or add you under another name.`
    case 'name-unusable':
      return `You signed in at ${at}${as}, which cannot be the name of a user here. An administrator can add you under another name.`
    case 'password-must-change':
      return `Your password at ${at} has run out, or has to be changed before it is used. Change it where you sign in to Windows, then sign in here with the new one.`
    case 'not-allowed-at-provider':
      return `${at} does not let your account sign in: it is disabled there, has run out, or may not sign in now. Whoever looks after ${at} can say which.`
    case 'windows-not-signed-in':
      return `Your browser did not sign you in with Windows. It does on a PC that is signed in to ${at}, in a browser that is set to trust this address with that.`
    case 'not-in-directory':
      return `You are signed in to Windows as someone ${at} does not have: an account of another domain, or of this PC alone. Sign in to Windows with your account at ${at}, or sign in here another way.`
    case 'provider-refused':
      return `${at} did not confirm who you are, so you are not signed in. Try again. If it happens again, the host's log tells whoever runs this deployment why.`
    case 'provider-unreachable':
      return `${at} cannot be reached right now. Try again in a while.`
    case 'attempt-over':
      return 'Signing in took too long, or was begun in another window. Try again.'
    case 'method-unavailable':
      return 'That way of signing in is not offered here.'
    default:
      return 'Signing in did not work. Try again.'
  }
}

interface SignInProps {
  /** The sign-in methods that are offered beside a password. */
  methods: OfferedSignInMethod[]
  /** Whether a password is taken from administrators alone, which is said before anyone types one. */
  forAdministrators: boolean
}

function SignIn({ methods, forAdministrators }: SignInProps) {
  const formId = useId()
  const signedIn = useSignedIn()
  const [name, setName] = useState('')
  const [password, setPassword] = useState('')
  const signingIn = useMutation({ mutationFn: () => signIn(name, password), onSuccess: signedIn })

  // Why signing in with a method did not work just now, which the host left to be said once.
  const [problem] = useState(readSignInProblem)
  useEffect(forgetSignInProblem, [])

  // The method someone picked whose directory checks a name and a password, which are then typed here. Someone
  // whose browser did not sign them in with Windows is shown that method again, where they can type instead.
  const [directory, setDirectory] = useState<OfferedSignInMethod | null>(() =>
    problem?.code === 'windows-not-signed-in'
      ? (methods.find((method) => method.name === problem.method && method.takesPassword) ?? null)
      : null,
  )
  const [saidOnce, setSaidOnce] = useState(problem)

  // The page the browser was going to, which it ends up on once it is back from a provider.
  const returnTo = `${window.location.pathname}${window.location.search}`
  const offersMethods = methods.length > 0

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (name.trim() !== '' && password !== '' && !signingIn.isPending) {
      signingIn.mutate()
    }
  }

  if (directory !== null) {
    return (
      <DirectorySignIn
        method={directory}
        returnTo={returnTo}
        said={saidOnce === null ? null : sayOf(saidOnce)}
        onBack={() => {
          setSaidOnce(null)
          setDirectory(null)
        }}
      />
    )
  }

  return (
    <Before title="Sign in">
      {saidOnce && (
        <div className="note warning" role="alert">
          <p>{sayOf(saidOnce)}</p>
        </div>
      )}
      {offersMethods && (
        <div className="gate-methods">
          {/*
            A method whose directory checks a name and a password has them typed here, on a page of its own
            that also offers the Windows sign-in of the PC when the method takes that. Any other is an address
            the browser goes to, not a request of the page: the provider's own page comes next, or the browser
            is asked for the ticket it has from the domain.
          */}
          {methods.map((method) =>
            method.takesPassword ? (
              <button
                key={method.id}
                type="button"
                className="button primary"
                onClick={() => {
                  setSaidOnce(null)
                  setDirectory(method)
                }}
              >
                Sign in with {method.name}
              </button>
            ) : (
              <a
                key={method.id}
                className="button primary"
                href={
                  method.takesWindowsSignIn ? windowsSignInAddress(method.id, returnTo) : signInMethodAddress(method.id, returnTo)
                }
              >
                Sign in with {method.name}
              </a>
            ),
          )}
          <p className="gate-or">
            {forAdministrators ? 'or, for administrators, with a password' : 'or with a password'}
            {/* A method that takes a password too: the one asked for here is the one this deployment keeps. */}
            {methods.some((method) => method.takesPassword) && ` that ${applicationName} keeps`}
          </p>
        </div>
      )}
      {forAdministrators && !offersMethods && (
        <p className="field-hint">Only administrators sign in with a password here.</p>
      )}
      <form className="gate-form" onSubmit={submit} noValidate>
        <div className="field">
          <label htmlFor={`${formId}-name`}>Name</label>
          <input
            id={`${formId}-name`}
            type="text"
            value={name}
            maxLength={maxUserNameLength}
            autoFocus={!offersMethods}
            autoComplete="username"
            autoCapitalize="none"
            spellCheck={false}
            onChange={(event) => setName(event.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor={`${formId}-password`}>Password</label>
          <input
            id={`${formId}-password`}
            type="password"
            value={password}
            maxLength={maxPasswordLength}
            autoComplete="current-password"
            onChange={(event) => setPassword(event.target.value)}
          />
        </div>
        {signingIn.isError && <ErrorNote error={signingIn.error} />}
        <button
          type="submit"
          className={offersMethods ? 'button' : 'button primary'}
          disabled={name.trim() === '' || password === '' || signingIn.isPending}
        >
          Sign in
        </button>
        <p className="field-hint">An administrator of this deployment adds users, and gives a new password to one who forgot theirs.</p>
      </form>
    </Before>
  )
}

/** The longest name and the longest password a directory is shown. */
const maxDirectoryNameLength = 256
const maxDirectoryPasswordLength = 256

interface DirectorySignInProps {
  method: OfferedSignInMethod
  /** The page the browser was going to, which it ends up on when it signs in with Windows. */
  returnTo: string
  /** What is to be said first: why the browser was not signed in with Windows just now. */
  said: string | null
  onBack: () => void
}

/**
 * Signing in with a method whose directory checks a name and a password: the ones someone has
 * at the directory, which are typed here, shown to the directory, and kept nowhere. Why it did
 * not work is said as it is for any method, but for a name and a password that were not taken,
 * of which no more is said than that. A method that also takes the Windows sign-in of the PC
 * offers that first, since it takes nothing typed.
 */
function DirectorySignIn({ method, returnTo, said: saidFirst, onBack }: DirectorySignInProps) {
  const formId = useId()
  const signedIn = useSignedIn()
  const [name, setName] = useState('')
  const [password, setPassword] = useState('')
  const signingIn = useMutation({ mutationFn: () => signInWithMethod(method.id, name, password), onSuccess: signedIn })

  const refused = signingIn.error instanceof ApiError ? signInProblemOf(signingIn.error.problem, signingIn.error.code) : null
  const said = refused !== null && refused.code !== 'not-taken' ? sayOf(refused) : null

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (name.trim() !== '' && password !== '' && !signingIn.isPending) {
      signingIn.mutate()
    }
  }

  return (
    <Before title={`Sign in with ${method.name}`}>
      {saidFirst !== null && !signingIn.isError && (
        <div className="note warning" role="alert">
          <p>{saidFirst}</p>
          <p>You can type your name and your password below.</p>
        </div>
      )}
      {method.takesWindowsSignIn && (
        <div className="gate-methods">
          <a className="button primary" href={windowsSignInAddress(method.id, returnTo)}>
            Use the Windows sign-in of this PC
          </a>
          <p className="field-hint">
            For a PC that is signed in to {method.name}. If the browser asks for a name and a password in a window of
            its own, it is not set up for this: cancel that, and type them below.
          </p>
          <p className="gate-or">or type your name and your password</p>
        </div>
      )}
      <form className="gate-form" onSubmit={submit} noValidate>
        <div className="field">
          <label htmlFor={`${formId}-name`}>Name</label>
          <input
            id={`${formId}-name`}
            type="text"
            value={name}
            maxLength={maxDirectoryNameLength}
            autoFocus
            autoComplete="username"
            autoCapitalize="none"
            spellCheck={false}
            aria-describedby={`${formId}-name-hint`}
            onChange={(event) => setName(event.target.value)}
          />
          <p className="field-hint" id={`${formId}-name-hint`}>
            The name you sign in to Windows with at {method.name}, such as <span className="mono">ana</span>.
          </p>
        </div>
        <div className="field">
          <label htmlFor={`${formId}-password`}>Password</label>
          <input
            id={`${formId}-password`}
            type="password"
            value={password}
            maxLength={maxDirectoryPasswordLength}
            autoComplete="current-password"
            onChange={(event) => setPassword(event.target.value)}
          />
        </div>
        {signingIn.isError &&
          (said !== null ? (
            <div className="note warning" role="alert">
              <p>{said}</p>
            </div>
          ) : (
            <ErrorNote error={signingIn.error} />
          ))}
        <div className="gate-actions">
          <button type="submit" className="button primary" disabled={name.trim() === '' || password === '' || signingIn.isPending}>
            Sign in
          </button>
          <button type="button" className="button" onClick={onBack}>
            Sign in another way
          </button>
        </div>
        <p className="field-hint">Your password is shown to {method.name} to check it, and is not kept here.</p>
      </form>
    </Before>
  )
}

function SetUp() {
  const formId = useId()
  const signedIn = useSignedIn()
  const [code, setCode] = useState('')
  const [name, setName] = useState('')
  const [password, setPassword] = useState('')
  const [again, setAgain] = useState('')
  const settingUp = useMutation({ mutationFn: () => setUp(code, name, password), onSuccess: signedIn })
  const ready = code.trim() !== '' && name.trim() !== '' && isChosenPassword(password, again)

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (ready && !settingUp.isPending) {
      settingUp.mutate()
    }
  }

  return (
    <Before title="Set up this deployment">
      <p>
        This deployment has no administrator yet. Whoever runs it makes the first one here: the host has written a
        setup code to its log, which proves that you can read it.
      </p>
      <form className="gate-form" onSubmit={submit} noValidate>
        <div className="field">
          <label htmlFor={`${formId}-code`}>Setup code</label>
          <input
            id={`${formId}-code`}
            type="text"
            className="mono"
            value={code}
            autoFocus
            autoComplete="off"
            spellCheck={false}
            placeholder="XXXX-XXXX-XXXX-XXXX"
            aria-describedby={`${formId}-code-hint`}
            onChange={(event) => setCode(event.target.value)}
          />
          <p className="field-hint" id={`${formId}-code-hint`}>
            Look in the host's log for “setup code”. It is another each time the host starts.
          </p>
        </div>
        <div className="field">
          <label htmlFor={`${formId}-name`}>Your name as a user</label>
          <input
            id={`${formId}-name`}
            type="text"
            value={name}
            maxLength={maxUserNameLength}
            autoComplete="username"
            autoCapitalize="none"
            spellCheck={false}
            aria-describedby={`${formId}-name-hint`}
            onChange={(event) => setName(event.target.value)}
          />
          <p className="field-hint" id={`${formId}-name-hint`}>
            Lower-case letters, digits, and . _ - @, such as <span className="mono">ana</span> or{' '}
            <span className="mono">ana@example.com</span>. What you change is recorded under it.
          </p>
        </div>
        <NewPasswordFields
          formId={formId}
          label="Password"
          password={password}
          again={again}
          onPassword={setPassword}
          onAgain={setAgain}
        />
        {settingUp.isError && <ErrorNote error={settingUp.error} />}
        <button type="submit" className="button primary" disabled={!ready || settingUp.isPending}>
          Set up and sign in
        </button>
        <p className="field-hint">
          This also creates the schemas and tables AbcDw keeps in its database, where they are missing.
        </p>
      </form>
    </Before>
  )
}

function ChooseAPassword({ name }: { name: string }) {
  const formId = useId()
  const queryClient = useQueryClient()
  const signedIn = useSignedIn()
  const [current, setCurrent] = useState('')
  const [password, setPassword] = useState('')
  const [again, setAgain] = useState('')
  const changing = useMutation({ mutationFn: () => changePassword(current, password), onSuccess: signedIn })
  const leaving = useMutation({
    mutationFn: signOut,
    onSettled: () => queryClient.invalidateQueries({ queryKey: sessionKeys.session }),
  })
  const ready = current !== '' && isChosenPassword(password, again)

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (ready && !changing.isPending) {
      changing.mutate()
    }
  }

  return (
    <Before title="Choose a password">
      <p>
        You are signed in as <strong>{name}</strong> with a password that someone else chose. Choose one of your own
        to go on: nobody but you is to know it.
      </p>
      <form className="gate-form" onSubmit={submit} noValidate>
        <div className="field">
          <label htmlFor={`${formId}-current`}>The password you were given</label>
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
        {changing.isError && <ErrorNote error={changing.error} />}
        <div className="gate-actions">
          <button type="submit" className="button primary" disabled={!ready || changing.isPending}>
            Change password
          </button>
          <button type="button" className="button" disabled={leaving.isPending} onClick={() => leaving.mutate()}>
            Sign out
          </button>
        </div>
      </form>
    </Before>
  )
}
