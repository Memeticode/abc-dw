import { test as base, expect } from '@playwright/test'
import { readEnvironment, requestHeader, sessionCookie, sql, startHost, templateDatabase } from './environment.ts'

// What a browser test starts from: the application, running over a database of the test's own,
// with the test signed in as its administrator.

/** The application as one test has it. */
export interface App {
  /** Where its host answers. The addresses a test opens and asks are relative to it. */
  url: string
  /** The name of its database in the container, for setup that only SQL can do, such as a table a dataset reads. */
  database: string
}

/**
 * What a browser holds that is signed in as the administrator every test's database has: the
 * cookie of their session. A cookie is for an address whatever its port, so it is good for
 * the host of every test.
 */
export const signedIn = () => ({
  cookies: [
    {
      name: sessionCookie,
      value: readEnvironment().session,
      domain: '127.0.0.1',
      path: '/',
      expires: -1,
      httpOnly: true,
      secure: false,
      sameSite: 'Strict' as const,
    },
  ],
  origins: [],
})

/** What a browser holds that is signed in as nobody, for a test of signing in: `test.use({ storageState: signedOut })`. */
export const signedOut = { cookies: [], origins: [] }

interface Fixtures {
  /**
   * Variables of the host's environment to set otherwise than a test's host has them, such as a
   * script the agent answers from: `test.use({ hostSettings: { ... } })`.
   */
  hostSettings: Record<string, string>
  /** A host over a database that is set up, has an administrator, and holds nothing else, both the test's own. */
  app: App
  /** What went wrong in the page without being caught, which no test expects. */
  pageErrors: string[]
}

let made = 0

/**
 * A test of the application in a browser. Each has a database and a host to itself, so what
 * one test registers is not there for another, and a page it opens and a request it sends
 * go to that host.
 */
export const test = base.extend<Fixtures>({
  hostSettings: [{}, { option: true }],

  app: async ({ hostSettings }, provide, testInfo) => {
    const environment = readEnvironment()
    const database = `t${testInfo.workerIndex}_${process.pid}_${Date.now().toString(36)}_${made++}`
    sql(environment, `CREATE DATABASE "${database}" TEMPLATE "${templateDatabase}"`)
    const host = await startHost(environment, database, hostSettings)
    try {
      await provide({ url: host.url, database })
    } finally {
      await host.stop()
    }
  },

  baseURL: async ({ app }, provide) => {
    await provide(app.url)
  },

  // The page and the requests of a test are signed in as the administrator, unless the test says otherwise.
  // oxlint-disable-next-line no-empty-pattern
  storageState: async ({}, provide) => {
    await provide(signedIn())
  },

  // A request a test sends to the API itself says that it comes from a client of the API, as the
  // front end's requests do. The page is not given the header: the front end has to send it.
  request: async ({ playwright, app, storageState }, provide) => {
    const context = await playwright.request.newContext({
      baseURL: app.url,
      extraHTTPHeaders: requestHeader,
      storageState,
    })
    await provide(context)
    await context.dispose()
  },

  // Every test has it, asked for or not: an error nobody caught fails the test that met it.
  pageErrors: [
    async ({ page }, provide) => {
      const errors: string[] = []
      page.on('pageerror', (error) => errors.push(error.message))
      await provide(errors)
      expect(errors, 'errors in the page that nothing caught').toEqual([])
    },
    { auto: true },
  ],
})

export { expect }
