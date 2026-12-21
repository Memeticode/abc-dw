import { defineConfig } from '@playwright/test'

// The browser tests. Each drives the real host, serving the front end as it is built, over a
// database of its own in a throwaway PostgreSQL container, which the support folder sets up.
// The front end is built with what is installed in src/AbcDw.Web. The tests are in a folder
// for each feature of the application, and in sign-in and shell for what is around the features.
//
//   npm test             runs them all
//   npm test -- sign-in  runs those of one folder, or of one file by its name
//   npm run test:ui      opens Playwright's own window, to run, watch, and step through them
//
// They need the .NET SDK, Docker, and Microsoft Edge on the machine. Another browser that is
// installed can be named in ABCDW_E2E_CHANNEL, such as chrome. With ABCDW_E2E_SKIP_BUILD=1 the
// host and the front end are used as they were last built for the tests.
export default defineConfig({
  testDir: '.',
  globalSetup: './support/globalSetup.ts',
  globalTeardown: './support/globalTeardown.ts',
  fullyParallel: true,
  // Three at a time, where Playwright would run one for every two processors. Each test has a
  // browser, a host, and a database at work for it: with six at a time on twelve processors a
  // run took as long, and single tests so much longer that some ran out of their time. Another
  // number is given to a run with --workers.
  workers: 3,
  forbidOnly: !!process.env.CI,
  // A test that fails now and then is to be seen, not run again until it passes.
  retries: 0,
  reporter: [['list'], ['html', { open: 'never' }]],
  use: {
    channel: process.env.ABCDW_E2E_CHANNEL ?? 'msedge',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
})
