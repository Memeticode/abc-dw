import { defineConfig } from '@playwright/test'

// The browser tests. Each drives the real host, serving the front end as it is built, over a
// database of its own in a throwaway PostgreSQL container, which e2e/support sets up.
//
//   npm run test:e2e       runs them all
//   npm run test:e2e:ui    opens Playwright's own window, to run, watch, and step through them
//
// They need the .NET SDK, Docker, and Microsoft Edge on the machine. Another browser that is
// installed can be named in ABCDW_E2E_CHANNEL, such as chrome. With ABCDW_E2E_SKIP_BUILD=1 the
// host and the front end are used as they were last built for the tests.
export default defineConfig({
  testDir: './e2e',
  globalSetup: './e2e/support/globalSetup.ts',
  globalTeardown: './e2e/support/globalTeardown.ts',
  fullyParallel: true,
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
