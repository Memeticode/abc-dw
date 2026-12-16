/**
 * An error answer of the API. The message is the text to show the user: the `detail` of the
 * problem document the API answered with, or an explanation that the server gave no answer.
 */
export class ApiError extends Error {
  /** The HTTP status, or 0 when the server could not be reached at all. */
  readonly status: number

  /** The `code` of the problem, which only the few errors a page tells apart have. Null for the rest. */
  readonly code: string | null

  /**
   * Where the fault is in SQL that was sent and that the database cannot read: the first
   * character, counted from zero, and how many there are. Null for every other error, and
   * when the database could not tell.
   */
  readonly place: { position: number; length: number } | null

  /**
   * The problem document the API answered with, for the few errors that say more than their
   * words: what else it holds is for the page that asked to read. Null when the server gave none.
   */
  readonly problem: Record<string, unknown> | null

  constructor(
    status: number,
    message: string,
    code: string | null = null,
    place: { position: number; length: number } | null = null,
    problem: Record<string, unknown> | null = null,
  ) {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.code = code
    this.place = place
    this.problem = problem
  }
}

/** The text to show for anything that was thrown. */
export function errorText(error: unknown): string {
  return error instanceof Error ? error.message : 'Something went wrong.'
}

/**
 * Whether an error says that the database lacks a schema or table of AbcDw's own. Those are
 * created on the Administration page and nowhere else, so that is where such an error points.
 */
export function isNotSetUp(error: unknown): error is ApiError {
  return error instanceof ApiError && error.code === 'database-not-set-up'
}

/**
 * Whether an error says that nobody is signed in: the session ended, or there never was one.
 */
export function isNotSignedIn(error: unknown): error is ApiError {
  return error instanceof ApiError && error.code === 'not-signed-in'
}

/**
 * The header every request carries that is not a GET. A page of another site can make the
 * browser send a request here with the user's session, and cannot make it send this, so the
 * API takes no change without it.
 */
const requestHeader = { 'X-AbcDw-Request': '1' }

let whenSessionEnds: (() => void) | null = null

/**
 * Says what to do when the API answers that the session has ended, or that it is for nothing
 * but choosing another password: whichever request finds that out, the application asks who
 * is signed in again and shows what follows from the answer.
 */
export function onSessionEnded(handler: () => void) {
  whenSessionEnds = handler
}

async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  let response: Response
  try {
    response = await fetch(`/api${path}`, {
      method,
      headers: body === undefined ? requestHeader : { ...requestHeader, 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body),
    })
  } catch {
    throw new ApiError(0, 'The server cannot be reached. Check that it is running, then try again.')
  }

  const text = await response.text()
  let json: unknown
  try {
    json = text === '' ? undefined : JSON.parse(text)
  } catch {
    json = undefined
  }

  if (!response.ok) {
    const problem = (json ?? {}) as { title?: string; detail?: string; code?: string; position?: number; length?: number }
    if (problem.code === 'not-signed-in' || problem.code === 'password-change-required') {
      whenSessionEnds?.()
    }

    throw new ApiError(
      response.status,
      problem.detail ?? problem.title ?? `The server answered with an error (${response.status}).`,
      typeof problem.code === 'string' ? problem.code : null,
      typeof problem.position === 'number' && typeof problem.length === 'number'
        ? { position: problem.position, length: problem.length }
        : null,
      typeof json === 'object' && json !== null ? (json as Record<string, unknown>) : null,
    )
  }

  return json as T
}

/** Sends requests to the API. Each path is relative to /api. */
export const api = {
  get: <T>(path: string) => request<T>('GET', path),
  post: <T>(path: string, body?: unknown) => request<T>('POST', path, body),
  put: <T>(path: string, body?: unknown) => request<T>('PUT', path, body),
  patch: <T>(path: string, body?: unknown) => request<T>('PATCH', path, body),
  delete: <T>(path: string) => request<T>('DELETE', path),
}
