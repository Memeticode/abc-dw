import { api } from './client'

// The endpoints for signing in and out, with the shapes they return.

/**
 * What a user may do. Each role may do what the one before it may, and more: a consumer
 * reads, an engineer also changes what the warehouse holds, and an administrator also
 * changes the deployment itself.
 */
export type UserRole = 'Consumer' | 'Engineer' | 'Administrator'

/** The roles, the least first. */
export const userRoles: UserRole[] = ['Consumer', 'Engineer', 'Administrator']

/** What each role may do, in a sentence. */
export const roleSays: Record<UserRole, string> = {
  Consumer: 'Sees what the warehouse holds, and changes nothing.',
  Engineer: 'Also changes sources, references, transformations, and validations, and refreshes them.',
  Administrator: 'Also changes the deployment itself: its database, secrets, connections, and users.',
}

/** The user who is signed in. */
export interface SessionUser {
  /** The name that changes made by this user are recorded under. */
  name: string
  role: UserRole
  /** True when someone else chose the user's password, so that they do nothing until they have chosen another. */
  mustChangePassword: boolean
  /** What the sign-in method the user signs in with is called, or null for one who signs in with a password. */
  signInMethod: string | null
}

/** A sign-in method that is offered beside a password to someone who is about to sign in. */
export interface OfferedSignInMethod {
  id: string
  /** What it is called, as in "Sign in with Contoso". */
  name: string
  /** True for a method whose directory checks a name and a password that are typed here. */
  takesPassword: boolean
  /**
   * True for a method that signs in whoever is signed in to Windows on the PC, with nothing typed.
   * A method that takes neither this nor a password is one a browser signs in with at its provider.
   */
  takesWindowsSignIn: boolean
}

/** Who is signed in, and for someone who is not, whether there is anyone to sign in as and how one signs in. */
export interface Session {
  /** The user who is signed in, or null when nobody is. */
  user: SessionUser | null
  /** True when the deployment has no administrator who may sign in, so that its first one is to be made. */
  needsSetup: boolean
  /** The sign-in methods that are offered beside a password. Empty for someone who is signed in. */
  methods: OfferedSignInMethod[]
  /** True when a password is taken from administrators alone, for someone who is about to sign in to be told. */
  passwordsAreForAdministrators: boolean
}

/** The shortest and the longest password a user can have, and the longest name. */
export const minPasswordLength = 12
export const maxPasswordLength = 200
export const maxUserNameLength = 100

/** Whether a new password that was typed twice can be sent: long enough, and the same both times. */
export const isChosenPassword = (password: string, again: string) =>
  password.length >= minPasswordLength && password === again

export const sessionKeys = {
  session: ['session'] as const,
}

export const getSession = () => api.get<Session>('/session')

export const signIn = (name: string, password: string) => api.post<Session>('/session', { name, password })

export const signOut = () => api.delete<void>('/session')

/** Gives the user who is signed in another password. Every session they have ends, and one begins here. */
export const changePassword = (current: string, replacement: string) =>
  api.put<Session>('/session/password', { current, replacement })

/**
 * Signs in with a name and a password that the directory of a sign-in method checks. When
 * nobody is signed in, the error says why under its code, with the method and the name the
 * directory gave in its problem, as {@link signInProblemOf} reads them.
 */
export const signInWithMethod = (id: string, name: string, password: string) =>
  api.post<Session>(`/session/methods/${encodeURIComponent(id)}`, { name, password })

/**
 * The address a browser goes to, to sign in with a sign-in method: it is sent to the method's
 * provider, and ends up on a page of the application once it is back.
 */
export const signInMethodAddress = (id: string, returnTo: string) =>
  `/api/session/methods/${encodeURIComponent(id)}/start?returnTo=${encodeURIComponent(returnTo)}`

/**
 * The address a browser goes to, to sign in as whoever is signed in to Windows on the PC: the
 * host asks the browser for the ticket it has from the domain, and the browser ends up on a
 * page of the application, or back where people sign in when it had no ticket to show.
 */
export const windowsSignInAddress = (id: string, returnTo: string) =>
  `/api/session/methods/${encodeURIComponent(id)}/windows?returnTo=${encodeURIComponent(returnTo)}`

/** Why signing in with a sign-in method did not work, as the host left it for the page that signs in. */
export interface SignInProblem {
  /** Why, as one of the words the host has for it, such as `not-added` or `no-role`. */
  code: string
  /** What the method is called, when it was through one that is there. */
  method: string | null
  /** What the provider calls whoever signed in there, when the provider said so. */
  name: string | null
}

/** The cookie the host leaves why in. It lasts two minutes, and is taken away once it has been read. */
const signInProblemCookie = 'abcdw_sign_in_problem'

/** Why signing in with a method did not work just now, or null when nothing is left to say. */
export function readSignInProblem(): SignInProblem | null {
  const left = document.cookie.split('; ').find((cookie) => cookie.startsWith(`${signInProblemCookie}=`))
  if (left === undefined) {
    return null
  }

  try {
    const problem = JSON.parse(decodeURIComponent(left.slice(signInProblemCookie.length + 1))) as Partial<SignInProblem>
    return typeof problem.code === 'string' ? { code: problem.code, method: problem.method ?? null, name: problem.name ?? null } : null
  } catch {
    return null
  }
}

/**
 * Why signing in with a name and a password that a directory checks did not work, as the answer
 * says it, or null for an error that says nothing of the kind.
 */
export function signInProblemOf(problem: Record<string, unknown> | null, code: string | null): SignInProblem | null {
  if (code === null) {
    return null
  }

  const text = (value: unknown) => (typeof value === 'string' ? value : null)
  return { code, method: text(problem?.method), name: text(problem?.name) }
}

/** Takes away what the host left of why, so that it is said once. */
export function forgetSignInProblem() {
  document.cookie = `${signInProblemCookie}=; Max-Age=0; Path=/`
}

/** Makes the first administrator of a deployment that has none, with the setup code from the host's log. */
export const setUp = (code: string, name: string, password: string) =>
  api.post<Session>('/setup', { code, name, password })
