import { test as base, expect } from '@playwright/test'
import { readEnvironment, sql, startHost, templateDatabase } from './environment.ts'

// What a browser test starts from: the application, running over a database of the test's own.

/** The application as one test has it. */
export interface App {
  /** Where its host answers. The addresses a test opens and asks are relative to it. */
  url: string
  /** The name of its database in the container, for setup that only SQL can do, such as a table a dataset reads. */
  database: string
}

interface Fixtures {
  /** A host over a database that is set up and holds nothing, both the test's own. */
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
  // Playwright reads what a fixture needs from the names in its first parameter, so one that needs nothing still has it.
  // oxlint-disable-next-line no-empty-pattern
  app: async ({}, provide, testInfo) => {
    const environment = readEnvironment()
    const database = `t${testInfo.workerIndex}_${process.pid}_${Date.now().toString(36)}_${made++}`
    sql(environment, `CREATE DATABASE "${database}" TEMPLATE "${templateDatabase}"`)
    const host = await startHost(environment, database)
    try {
      await provide({ url: host.url, database })
    } finally {
      await host.stop()
    }
  },

  baseURL: async ({ app }, provide) => {
    await provide(app.url)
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
