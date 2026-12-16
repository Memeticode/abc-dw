import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useId, useState, type FormEvent, type ReactNode } from 'react'
import { ApiError } from '../api/client'
import {
  changePassword,
  getSession,
  isChosenPassword,
  maxPasswordLength,
  maxUserNameLength,
  sessionKeys,
  setUp,
  signIn,
  signOut,
  type Session,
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
    return <SignIn />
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

function SignIn() {
  const formId = useId()
  const signedIn = useSignedIn()
  const [name, setName] = useState('')
  const [password, setPassword] = useState('')
  const signingIn = useMutation({ mutationFn: () => signIn(name, password), onSuccess: signedIn })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (name.trim() !== '' && password !== '' && !signingIn.isPending) {
      signingIn.mutate()
    }
  }

  return (
    <Before title="Sign in">
      <form className="gate-form" onSubmit={submit} noValidate>
        <div className="field">
          <label htmlFor={`${formId}-name`}>Name</label>
          <input
            id={`${formId}-name`}
            type="text"
            value={name}
            maxLength={maxUserNameLength}
            autoFocus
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
        <button type="submit" className="button primary" disabled={name.trim() === '' || password === '' || signingIn.isPending}>
          Sign in
        </button>
        <p className="field-hint">An administrator of this deployment adds users, and gives a new password to one who forgot theirs.</p>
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
