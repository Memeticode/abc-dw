import type { Page } from '@playwright/test'
import { expect, signedOut, test } from '../support/app.ts'
import { administrator, readEnvironment, setupCodeOf, sql, startHost } from '../support/environment.ts'

// Signing in: that nothing of the application is shown to someone who is not signed in, how
// a deployment's first administrator is made, how users are added and what each role is
// offered, and what ends a session.

const features = (page: Page) => page.getByRole('navigation', { name: 'Features' })

/** The users, which are the first part of the section of that name: how they sign in is said under them. */
const users = (page: Page) =>
  page
    .locator('section[aria-labelledby="users"] .connections-part')
    .filter({ has: page.getByRole('heading', { level: 3, name: 'Users', exact: true }) })

/** The list of the sections of the Administration page. */
const sections = (page: Page) => page.getByRole('complementary', { name: 'Sections of Administration' })

/** The list of the Data Sources page: the heading that opens where connections are managed, and the tree under it. */
const sources = (page: Page) => page.getByRole('complementary', { name: 'Connections, sources, and datasets' })

const signInHeading = (page: Page) => page.getByRole('heading', { level: 1, name: 'Sign in' })

/** Opens the window under the administrator's name at the foot of the navigation, and chooses one of its items. */
async function choose(page: Page, item: 'Change password' | 'Sign out') {
  await features(page).getByRole('button', { name: administrator.name, exact: true }).click()
  await page.getByRole('menu', { name: 'Your account' }).getByRole('menuitem', { name: item }).click()
}

async function signIn(page: Page, name: string, password: string) {
  await page.getByLabel('Name').fill(name)
  await page.getByLabel('Password').fill(password)
  await page.getByRole('button', { name: 'Sign in' }).click()
}

test.describe('someone who is not signed in', () => {
  test.use({ storageState: signedOut })

  test('is shown nothing but the way in, signs in to where they were going, and signs out again', async ({ page }) => {
    const asked: string[] = []
    page.on('request', (request) => {
      if (new URL(request.url()).pathname.startsWith('/api/')) asked.push(new URL(request.url()).pathname)
    })
    await page.goto('/data-sources')

    await expect(signInHeading(page)).toBeVisible()
    await expect(page).toHaveTitle('Sign in · AbcDw')
    await expect(features(page)).toHaveCount(0)

    // Nothing of the application was asked of the server either: only who is signed in.
    await page.waitForLoadState('networkidle')
    expect([...new Set(asked)]).toEqual(['/api/session'])

    // A wrong password says no more than that the two do not go together.
    await signIn(page, administrator.name, 'not the password at all')
    await expect(page.getByRole('alert')).toContainText('The name or the password is not right')
    await expect(signInHeading(page)).toBeVisible()

    // The right one opens the page the address named, under the user's name. That page opens on its connections.
    await signIn(page, administrator.name.toUpperCase(), administrator.password)
    await expect(page.getByRole('heading', { level: 1, name: 'Data Sources' })).toBeVisible()
    await expect(page).toHaveURL(/\/data-sources\/connections$/)
    await expect(features(page).getByText(administrator.name)).toBeVisible()

    // Signed out, the way in is all there is again, and coming back does not change that.
    await choose(page, 'Sign out')
    await expect(signInHeading(page)).toBeVisible()
    await page.reload()
    await expect(signInHeading(page)).toBeVisible()
    await expect(features(page)).toHaveCount(0)
  })
})

test("the first administrator of a new deployment is made with the setup code from the host's log", async ({ browser }) => {
  // A deployment as it is first started: a host over a database that holds nothing at all.
  const environment = readEnvironment()
  const database = `new_${Date.now().toString(36)}`
  sql(environment, `CREATE DATABASE "${database}"`)
  const host = await startHost(environment, database)
  try {
    const context = await browser.newContext({ baseURL: host.url, storageState: signedOut })
    const page = await context.newPage()
    await page.goto('/')
    await expect(page.getByRole('heading', { level: 1, name: 'Set up this deployment' })).toBeVisible()
    const code = await setupCodeOf(host)

    // Without the code from the log, nobody is made anything.
    await page.getByLabel('Setup code').fill('AAAA-AAAA-AAAA-AAAA')
    await page.getByLabel('Your name as a user').fill('ana')
    await page.getByLabel('Password', { exact: true }).fill('the first password here')
    const setUp = page.getByRole('button', { name: 'Set up and sign in' })
    await expect(setUp).toBeDisabled()
    await page.getByLabel('Password, again').fill('the first password her')
    await expect(page.getByText('The two are not the same.')).toBeVisible()
    await page.getByLabel('Password, again').fill('the first password here')
    await setUp.click()
    await expect(page.getByRole('alert')).toContainText('The setup code is not what the host wrote to its log')

    // With it, they are the administrator, signed in, over a database that is set up.
    await page.getByLabel('Setup code').fill(code)
    await setUp.click()

    // Setting a database up is the longest single thing a page waits for: every schema, table,
    // and role of AbcDw's is made. With every other test's host busy beside it, it can take
    // longer than a page is otherwise given.
    await expect(page.getByRole('heading', { level: 1, name: 'Reference Data' })).toBeVisible({ timeout: 30_000 })
    await expect(features(page).getByText('ana')).toBeVisible()
    await page.goto('/administration/users')
    await expect(users(page).locator('tbody tr')).toHaveCount(1)
    await expect(users(page).locator('tbody tr')).toContainText('ana')
    await expect(users(page).locator('tbody tr')).toContainText('You')
    await expect(users(page).locator('tbody tr')).toContainText('Administrator')
    await page.waitForLoadState('networkidle')
    await expect(page.getByText('The database is not set up')).toHaveCount(0)
    expect(sql(environment, 'SELECT name || \' \' || role FROM access_registry.user_account', database)).toBe('ana Administrator')

    // The password is in the database as its hash alone, and the code is good for nothing more.
    const kept = sql(environment, 'SELECT password_hash FROM access_registry.user_password', database)
    expect(kept).toMatch(/^pbkdf2-sha256\$600000\$/)
    expect(kept).not.toContain('the first password here')
    const next = await (await browser.newContext({ baseURL: host.url, storageState: signedOut })).newPage()
    await next.goto('/')
    await expect(signInHeading(next)).toBeVisible()
  } finally {
    await host.stop()
  }
})

test('an administrator adds a user, who chooses a password of their own and is offered what their role allows', async ({
  app,
  browser,
  page,
  request,
}) => {
  expect(
    (
      await request.post('/api/references', {
        data: {
          id: 'currency',
          columns: [
            { name: 'code', dataKind: 'String', isNullable: false, maxLength: 3 },
            { name: 'name', dataKind: 'String' },
          ],
          keyColumns: ['code'],
        },
      })
    ).status(),
  ).toBe(201)

  // The administrator adds Ben as a consumer, with a password to pass on to him.
  await page.goto('/administration/users')
  await expect(users(page).locator('tbody tr')).toHaveCount(1)
  await users(page).getByRole('button', { name: 'New user' }).click()
  const adding = page.getByRole('dialog', { name: 'New user' })
  await adding.getByLabel('Name').fill('ben')
  await expect(adding.getByLabel('Role')).toHaveValue('Consumer')
  await expect(adding.getByRole('button', { name: 'Add user' })).toBeDisabled()
  await adding.getByRole('button', { name: 'Suggest one' }).click()
  const given = await adding.getByLabel('Password to sign in with once').inputValue()
  expect(given).toMatch(/^[a-z2-9]{4}(-[a-z2-9]{4}){3}$/)
  await adding.getByRole('button', { name: 'Add user' }).click()
  await expect(adding).toBeHidden()
  const row = users(page).locator('tbody tr', { hasText: 'ben' })
  await expect(row).toContainText('Consumer')
  await expect(row).toContainText('that someone else chose')
  await expect(row).toContainText(`by ${administrator.name}`)
  await expect(page.locator('body')).not.toContainText(given)

  // Nobody changes themselves: the administrator's own row offers nothing.
  const own = users(page).locator('tbody tr', { has: page.getByText('You', { exact: true }) })
  await expect(own).toContainText(administrator.name)
  await expect(own.getByRole('button')).toHaveCount(0)

  // Ben signs in, in a browser of his own, and has to choose a password before anything else.
  const ben = await (await browser.newContext({ baseURL: app.url, storageState: signedOut })).newPage()
  await ben.goto('/reference-data/currency')
  await signIn(ben, 'ben', given)
  await expect(ben.getByRole('heading', { level: 1, name: 'Choose a password' })).toBeVisible()
  await expect(features(ben)).toHaveCount(0)
  await ben.getByLabel('The password you were given').fill(given)
  await ben.getByLabel('New password', { exact: true }).fill('what ben chose himself')
  await ben.getByLabel('New password, again').fill('what ben chose himself')
  await ben.getByRole('button', { name: 'Change password' }).click()

  // As a consumer he reads what the warehouse holds, and is offered no way to change it.
  await expect(ben.getByRole('heading', { level: 2, name: 'currency' })).toBeVisible()
  await expect(features(ben).getByRole('link')).toHaveText(['Reference Data', 'Data Sources', 'Data Transformation', 'Semantic Layer', 'Reports'])
  await expect(features(ben).getByText('ben', { exact: true })).toBeVisible()
  await expect(ben.getByRole('group', { name: 'Description' })).toContainText('It has no description.')
  await ben.waitForLoadState('networkidle')
  for (const name of ['New', 'Delete reference', 'Add a column', 'Add a constraint', 'Add an index', 'Edit the column code']) {
    await expect(ben.getByRole('button', { name, exact: true })).toHaveCount(0)
  }

  await ben.getByRole('link', { name: 'Rows' }).click()
  await expect(ben.getByText('This reference has no rows yet')).toBeVisible()
  await expect(ben.getByRole('button', { name: /Add|Import/ })).toHaveCount(0)
  await ben.goto('/administration')
  await expect(ben.getByRole('heading', { name: 'Administration is not for your role' })).toBeVisible()

  // Nor is how a connection signs in: Data Sources does not open on it for him, the list has no heading for
  // it, and its address says so.
  await ben.goto('/data-sources')
  await expect(ben.getByRole('heading', { name: 'Nothing selected' })).toBeVisible()
  await expect(ben).toHaveURL(/\/data-sources$/)
  await expect(sources(ben).getByRole('heading')).toHaveText(['Databases', 'Directories'])
  await expect(sources(ben).getByRole('link', { name: 'This database' })).toBeVisible()
  await expect(sources(ben).getByRole('link', { name: 'Connections', exact: true })).toHaveCount(0)
  await ben.goto('/data-sources/connections')
  await expect(ben.getByRole('heading', { name: 'Managing connections is not for your role' })).toBeVisible()
  await ben.goto('/data-transformation/new')
  await expect(ben.getByRole('heading', { name: 'This is not for your role' })).toBeVisible()

  // The administrator makes him an engineer, which ends the session he had.
  await row.getByRole('button', { name: 'Change user ben' }).click()
  const changing = page.getByRole('dialog', { name: 'Change user ben' })
  await changing.getByLabel('Role').selectOption('Engineer')
  await changing.getByRole('button', { name: 'Change user' }).click()
  await expect(changing).toBeHidden()
  await expect(row).toContainText('Engineer')
  await expect(row).toContainText('With a password')
  await ben.goto('/reference-data/currency')
  await expect(signInHeading(ben)).toBeVisible()
  await signIn(ben, 'ben', 'what ben chose himself')

  // As an engineer he changes what the warehouse holds, and reads how the deployment is set up.
  await expect(ben.getByRole('button', { name: 'Delete reference' })).toBeVisible()
  await expect(ben.getByRole('button', { name: 'Add a column' })).toBeVisible()
  await expect(ben.getByRole('group', { name: 'Description' }).getByRole('button', { name: 'Add a description' })).toBeVisible()
  await features(ben).getByRole('link', { name: 'Administration' }).click()
  await sections(ben).getByRole('link', { name: 'Environment' }).click()
  await expect(ben.locator('.environment-card').getByRole('textbox', { name: 'Name' })).toBeDisabled()
  await sections(ben).getByRole('link', { name: 'Users' }).click()
  await expect(users(ben).locator('tbody tr')).toHaveCount(2)
  await expect(users(ben).getByText('Administrators add and change users.')).toBeVisible()

  // No section offers him a change.
  for (const section of ['Engine', 'Environment', 'Users', 'Secrets']) {
    await sections(ben).getByRole('link', { name: section, exact: true }).click()
    await expect(ben.getByRole('region', { name: section, exact: true })).toBeVisible()
    await ben.waitForLoadState('networkidle')
    await expect(
      ben.getByRole('button', { name: /New user|New method|New secret|Change user|Remove user|Save/ }),
    ).toHaveCount(0)
  }

  // Nor does where connections are managed, which he reads on Data Sources.
  await features(ben).getByRole('link', { name: 'Data Sources' }).click()
  await sources(ben).getByRole('link', { name: 'Connections', exact: true }).click()
  await expect(ben.getByRole('region', { name: 'Connections', exact: true })).toBeVisible()
  await expect(ben.getByText('There is no connection yet.')).toBeVisible()
  await ben.waitForLoadState('networkidle')
  await expect(ben.getByRole('button', { name: /New connection|Enable|Install/ })).toHaveCount(0)
})

test('a user changes their own password, which the one they have is asked for', async ({ page }) => {
  await page.goto('/reference-data')
  await expect(page.getByRole('menuitem')).toHaveCount(0)
  await choose(page, 'Change password')
  const changing = page.getByRole('dialog', { name: 'Change your password' })
  const change = changing.getByRole('button', { name: 'Change password' })

  // Not the password they have: nothing changes.
  await changing.getByLabel('The password you have now').fill('not the password they have')
  await changing.getByLabel('New password', { exact: true }).fill('a new one of some length')
  await changing.getByLabel('New password, again').fill('a new one of some length')
  await change.click()
  await expect(changing.getByRole('alert')).toContainText('The password you have now is not what you typed')

  await changing.getByLabel('The password you have now').fill(administrator.password)
  await change.click()
  await expect(changing).toBeHidden()

  // They stay signed in here, and the new password is the one that signs them in from now on.
  await page.reload()
  await expect(features(page).getByText(administrator.name)).toBeVisible()
  await choose(page, 'Sign out')
  await signIn(page, administrator.name, administrator.password)
  await expect(page.getByRole('alert')).toContainText('The name or the password is not right')
  await signIn(page, administrator.name, 'a new one of some length')
  await expect(features(page).getByText(administrator.name)).toBeVisible()
})

test('a session that has ended sends its user back to the way in, whatever they do next', async ({ app, page }) => {
  await page.goto('/reference-data')
  await expect(features(page).getByText(administrator.name)).toBeVisible()

  // As when an administrator changed what they may do, or the session grew old.
  sql(readEnvironment(), 'DELETE FROM access_registry.user_session', app.database)
  await features(page).getByRole('link', { name: 'Data Sources' }).click()

  await expect(signInHeading(page)).toBeVisible()
  await expect(features(page)).toHaveCount(0)
})
