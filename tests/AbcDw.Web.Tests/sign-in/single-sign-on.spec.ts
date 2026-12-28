import path from 'node:path'
import type { APIRequestContext, Browser, Page } from '@playwright/test'
import { expect, signedOut, test } from '../support/app.ts'
import { administrator, containerLabel, docker, repoRoot } from '../support/environment.ts'

// Signing in with a sign-in method, against a provider that is one: Keycloak, in a container
// that lasts as long as these tests, with the realm the development environment has. A browser
// goes the whole way: from the page that signs in to the provider's own page and back.

// One provider for these tests, so they run one after another in one worker.
test.describe.configure({ mode: 'serial' })

/** The image the development environment runs, which .dev/docker-compose.yml names too. */
const image = 'quay.io/keycloak/keycloak:26.8.2-2'

/**
 * What the realm in .dev/seed/keycloak holds: the client AbcDw is there, and three people. Ana is
 * in the group of the engineers there, Carla in that of the administrators, and Ben in none.
 */
const client = { id: 'abcdw', secret: 'abcdw_client_dev_only' }
const ana = { name: 'ana', password: 'ana_dev_only' }
const ben = { name: 'ben', password: 'ben_dev_only' }
const carla = { name: 'carla', password: 'carla_dev_only' }

const container = `abcdw-e2e-keycloak-${process.pid}`

/** The address the provider is known by, once its container answers. */
let provider = ''

test.beforeAll(async () => {
  // It reads its realm and starts in half a minute or so, and longer when the machine is busy.
  test.setTimeout(240_000)
  docker(
    'run', '-d', '--rm',
    '--name', container,
    '--label', containerLabel,
    '-p', '127.0.0.1::8080',
    '-v', `${path.join(repoRoot, '.dev', 'seed', 'keycloak')}:/opt/keycloak/data/import:ro`,
    image, 'start-dev', '--import-realm',
  )
  const port = docker('port', container, '8080/tcp').split('\n')[0].split(':').pop()
  provider = `http://127.0.0.1:${port}/realms/abcdw`

  for (let attempt = 0; ; attempt++) {
    try {
      if ((await fetch(`${provider}/.well-known/openid-configuration`)).ok) return
    } catch {
      // It does not listen yet.
    }

    if (attempt === 200) throw new Error(`The provider did not answer.\n${docker('logs', '--tail', '40', container)}`)
    await new Promise((resolve) => setTimeout(resolve, 1000))
  }
})

test.afterAll(() => {
  try {
    docker('rm', '-f', container)
  } catch {
    // It was never started, or has gone already.
  }
})

const features = (page: Page) => page.getByRole('navigation', { name: 'Features' })
const signInHeading = (page: Page) => page.getByRole('heading', { level: 1, name: 'Sign in' })

/** The two parts of the Users section of Administration: the users, and under them how they sign in. */
const usersSection = (page: Page) => page.getByRole('region', { name: 'Users', exact: true })
const usersCard = (page: Page) =>
  usersSection(page).locator('.connections-part').filter({ has: page.getByRole('heading', { level: 3, name: 'Users', exact: true }) })
const methodsCard = (page: Page) =>
  usersSection(page).locator('.connections-part').filter({ has: page.getByRole('heading', { level: 3, name: 'Sign-in methods' }) })
const userRow = (page: Page, name: string) => usersCard(page).locator('tbody tr').filter({ hasText: name })

/** Signs someone in on the provider's own page, which the browser was sent to. */
async function signInAtTheProvider(page: Page, who: { name: string; password: string }) {
  await page.locator('#username').fill(who.name)
  await page.locator('#password').fill(who.password)
  await page.locator('#kc-login').click()
}

/** Keeps the secret the provider gave, and adds the sign-in method that names it, through the API. */
async function addMethod(request: APIRequestContext) {
  expect((await request.put('/api/administration/secrets/keycloak_client', { data: { value: client.secret } })).ok()).toBe(true)
  const added = await request.post('/api/administration/sign-in-methods', {
    data: { id: 'keycloak', name: 'Keycloak', secret: 'keycloak_client', openIdConnect: { authority: provider, clientId: client.id } },
  })
  expect(added.status(), await added.text()).toBe(201)
}

/** A browser of its own, in which nobody is signed in, here or at the provider. */
async function newVisitor(browser: Browser, baseURL: string) {
  const context = await browser.newContext({ baseURL, storageState: signedOut })
  return { context, page: await context.newPage() }
}

test('an administrator adds a sign-in method, and someone they added signs in through the provider', async ({ page, request, app }) => {
  // The secret the provider gave is kept under Secrets, and the method names it.
  expect((await request.put('/api/administration/secrets/keycloak_client', { data: { value: client.secret } })).ok()).toBe(true)

  // How people sign in is said under the users, in the one section.
  await page.goto('/administration/users')
  const section = methodsCard(page)
  await expect(section.getByText('There is no sign-in method yet')).toBeVisible()
  const password = section.getByRole('row').filter({ hasText: 'The password AbcDw keeps' })
  await expect(password).toContainText('Everyone who has one')
  await expect(password).toContainText('Always')

  await section.getByRole('button', { name: 'New method' }).click()
  const adding = page.getByRole('dialog', { name: 'New sign-in method' })
  const address = adding.getByLabel('Address to give the provider')
  await expect(address).toHaveValue(`${app.url}/api/session/methods/{id}/callback`)
  await adding.getByLabel('ID', { exact: true }).fill('keycloak')
  await adding.getByLabel('Name', { exact: true }).fill('Keycloak')
  await adding.getByLabel('Provider address').fill(provider)

  // The address the provider is given follows the ID, since a provider asks for it first.
  await expect(address).toHaveValue(`${app.url}/api/session/methods/keycloak/callback`)
  await adding.getByLabel('Client ID').fill(client.id)
  await adding.getByLabel('Client secret').selectOption('keycloak_client')
  await adding.getByRole('button', { name: 'Add method' }).click()
  await expect(adding).toBeHidden()

  const method = section.getByRole('row').filter({ hasText: 'keycloak_client' })
  await expect(method).toContainText('Keycloak')
  await expect(method).toContainText(provider)
  await expect(method).toContainText('Those added under Users')
  await expect(method).toContainText('0 users, signed in for 10 hours')
  await expect(method).toContainText('Offered')

  // Trying it asks the provider, and signs nobody in.
  await method.getByRole('button', { name: 'Try sign-in method Keycloak' }).click()
  const trying = page.getByRole('dialog', { name: 'Try sign-in method Keycloak' })
  await expect(trying.getByRole('status')).toContainText('The provider answered.')
  await expect(trying).toContainText(`${provider}/protocol/openid-connect/token`)
  await trying.locator('footer').getByRole('button', { name: 'Close' }).click()

  // A user is added who signs in with it, in place of a password.
  await usersCard(page).getByRole('button', { name: 'New user' }).click()
  const newUser = page.getByRole('dialog', { name: 'New user' })
  await newUser.getByLabel('Name', { exact: true }).fill(ana.name)
  await newUser.getByLabel('Role').selectOption('Engineer')
  await newUser.getByLabel('Signs in with').selectOption({ label: 'Keycloak' })
  await expect(newUser.getByLabel('Password to sign in with once')).toHaveCount(0)
  await newUser.getByRole('button', { name: 'Add user' }).click()
  await expect(newUser).toBeHidden()
  const row = userRow(page, ana.name)
  await expect(row).toContainText('With Keycloak')
  await expect(row).toContainText('has not signed in yet')
  await expect(method).toContainText('1 user, signed in for 10 hours')

  // The administrator signs out, and she signs in from the page she was going to.
  await features(page).getByRole('button', { name: administrator.name, exact: true }).click()
  await page.getByRole('menu', { name: 'Your account' }).getByRole('menuitem', { name: 'Sign out' }).click()
  await expect(signInHeading(page)).toBeVisible()
  await page.goto('/data-sources')
  await page.getByRole('link', { name: 'Sign in with Keycloak' }).click()

  // The provider's own page takes her password. AbcDw never sees it.
  await expect(page).toHaveURL(new RegExp(`^${provider}/protocol/openid-connect/auth`))
  await signInAtTheProvider(page, ana)

  // Back, she is on that page, which opens on its connections, under her name, with what an engineer may do.
  await expect(page).toHaveURL(/\/data-sources\/connections$/)
  await expect(page.getByRole('heading', { level: 1, name: 'Data Sources' })).toBeVisible()
  await expect(features(page).getByText(ana.name, { exact: true })).toBeVisible()
  await expect(features(page).getByRole('link')).toHaveText(['Administration', 'Reference Data', 'Data Sources', 'Data Transformation', 'Semantic Layer', 'Reports'])

  // She has no password here to change: what she signs in with is the provider's.
  await features(page).getByRole('button', { name: ana.name, exact: true }).click()
  const account = page.getByRole('menu', { name: 'Your account' })
  await expect(account.getByRole('menuitem')).toHaveText(['Sign out'])
  await expect(page.locator('.user-menu-who')).toContainText('signed in with Keycloak')
  await page.keyboard.press('Escape')

  // And the list of users says that she has come. Her role is the one she was given here, whatever her groups there.
  await page.goto('/administration/users')
  await expect(userRow(page, ana.name)).toContainText(/as ana, first on/)
  await expect(userRow(page, ana.name)).toContainText('Engineer')
  await expect(userRow(page, ana.name)).not.toContainText('Given by their groups')
})

test('someone the provider vouches for whom nobody added is not let in, and is told why once', async ({ browser, request, app }) => {
  await addMethod(request)
  const context = await browser.newContext({ baseURL: app.url, storageState: signedOut })
  const page = await context.newPage()

  await page.goto('/reference-data')
  await page.getByRole('link', { name: 'Sign in with Keycloak' }).click()
  await signInAtTheProvider(page, ben)

  // Back on the page that signs in, where he was going, with why.
  await expect(page).toHaveURL(/\/reference-data$/)
  await expect(signInHeading(page)).toBeVisible()
  await expect(page.getByRole('alert')).toContainText(
    'You signed in at Keycloak as ben, but nobody has added you to this deployment.',
  )
  await expect(features(page)).toHaveCount(0)

  // It is said once.
  await page.reload()
  await expect(signInHeading(page)).toBeVisible()
  await expect(page.getByRole('alert')).toHaveCount(0)

  // Once an administrator has added him, he comes in without typing anything: the provider still knows him.
  const added = await request.post('/api/administration/users', { data: { name: ben.name, role: 'Consumer', signInMethod: 'keycloak' } })
  expect(added.status(), await added.text()).toBe(201)
  await page.getByRole('link', { name: 'Sign in with Keycloak' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Reference Data' })).toBeVisible()
  await expect(features(page).getByText(ben.name, { exact: true })).toBeVisible()
  await expect(features(page).getByRole('link')).toHaveText(['Reference Data', 'Data Sources', 'Data Transformation', 'Semantic Layer', 'Reports'])
  await context.close()
})

test('a method that is not offered is not shown where people sign in', async ({ browser, request, app }) => {
  await addMethod(request)
  const changed = await request.put('/api/administration/sign-in-methods/keycloak', {
    data: { name: 'Keycloak', isEnabled: false, secret: 'keycloak_client', openIdConnect: { authority: provider, clientId: client.id } },
  })
  expect(changed.ok(), await changed.text()).toBe(true)

  const context = await browser.newContext({ baseURL: app.url, storageState: signedOut })
  const page = await context.newPage()
  await page.goto('/reference-data')
  await expect(signInHeading(page)).toBeVisible()
  await expect(page.getByRole('link', { name: /Sign in with/ })).toHaveCount(0)

  // Going where the button led says so, and lets nobody in.
  await page.goto('/api/session/methods/keycloak/start?returnTo=%2Freference-data')
  await expect(page).toHaveURL(/\/reference-data$/)
  await expect(page.getByRole('alert')).toContainText('That way of signing in is not offered here.')
  await context.close()
})

test('a method that goes by the groups of the provider lets in whoever is in one, with the role it gives', async ({
  page,
  browser,
  request,
  app,
}) => {
  expect((await request.put('/api/administration/secrets/keycloak_client', { data: { value: client.secret } })).ok()).toBe(true)

  // The administrator says which of the provider's groups gives which role, and for how long someone stays signed in.
  await page.goto('/administration/users')
  await methodsCard(page).getByRole('button', { name: 'New method' }).click()
  const adding = page.getByRole('dialog', { name: 'New sign-in method' })
  await adding.getByLabel('ID', { exact: true }).fill('keycloak')
  await adding.getByLabel('Name', { exact: true }).fill('Keycloak')
  await adding.getByLabel('Provider address').fill(provider)
  await adding.getByLabel('Client ID').fill(client.id)
  await adding.getByLabel('Client secret').selectOption('keycloak_client')
  await expect(adding.getByLabel('Group 1', { exact: true })).toHaveCount(0)
  await adding.getByRole('radio', { name: /Whoever the provider gives a role/ }).check()
  await expect(adding.getByLabel('Claim that names the groups')).toHaveValue('groups')

  // Until a group gives a role, nobody would get in, so there is nothing to add yet.
  await expect(adding.getByRole('button', { name: 'Add method' })).toBeDisabled()
  await adding.getByLabel('Group 1', { exact: true }).fill('abcdw-administrators')
  await adding.getByLabel('Role of group 1', { exact: true }).selectOption('Administrator')
  await adding.getByRole('button', { name: 'Another group' }).click()
  await adding.getByLabel('Group 2', { exact: true }).fill('abcdw-engineers')
  await adding.getByLabel('Role of group 2', { exact: true }).selectOption('Engineer')
  await adding.getByLabel('Hours someone stays signed in').fill('8')
  await adding.getByRole('button', { name: 'Add method' }).click()
  await expect(adding).toBeHidden()

  const method = methodsCard(page).getByRole('row').filter({ hasText: 'keycloak_client' })
  await expect(method).toContainText('Whoever it gives a role')
  await expect(method).toContainText(/abcdw-administrators\s*gives Administrator/)
  await expect(method).toContainText(/abcdw-engineers\s*gives Engineer/)
  await expect(method).toContainText('0 users, signed in for 8 hours')

  // Carla is in the group of the administrators at the provider. Nobody added her here, and she comes in.
  const hers = await newVisitor(browser, app.url)
  await hers.page.goto('/administration/users')
  await hers.page.getByRole('link', { name: 'Sign in with Keycloak' }).click()
  await signInAtTheProvider(hers.page, carla)
  await expect(usersSection(hers.page)).toBeVisible()
  await expect(features(hers.page).getByText(carla.name, { exact: true })).toBeVisible()

  // She is a user from then on, an administrator by her groups, and may do what one may.
  await expect(userRow(hers.page, carla.name)).toContainText('Administrator')
  await expect(userRow(hers.page, carla.name)).toContainText('Given by their groups at Keycloak.')
  await expect(userRow(hers.page, carla.name)).toContainText('when they first signed in')
  await expect(usersCard(hers.page).getByRole('button', { name: 'New user' })).toBeVisible()
  await hers.context.close()

  // Her role is the provider's to say, so it is not changed here. Whether she may sign in is.
  await page.reload()
  await expect(method).toContainText('1 user, signed in for 8 hours')
  await userRow(page, carla.name).getByRole('button', { name: 'Change user carla' }).click()
  const changing = page.getByRole('dialog', { name: 'Change user carla' })
  await expect(changing).toContainText('Administrator, given by their groups at Keycloak.')
  await expect(changing.getByLabel('Role')).toHaveCount(0)
  await expect(changing.getByLabel('May sign in')).toBeChecked()
  await changing.getByRole('button', { name: 'Cancel' }).click()

  // Ana is in the group of the engineers, and comes in as one.
  const anas = await newVisitor(browser, app.url)
  await anas.page.goto('/data-sources')
  await anas.page.getByRole('link', { name: 'Sign in with Keycloak' }).click()
  await signInAtTheProvider(anas.page, ana)
  await expect(anas.page.getByRole('heading', { level: 1, name: 'Data Sources' })).toBeVisible()
  await expect(features(anas.page).getByRole('link')).toHaveText(['Administration', 'Reference Data', 'Data Sources', 'Data Transformation', 'Semantic Layer', 'Reports'])
  await anas.context.close()

  // Ben is in none of the groups: he is not let in, is told why, and is made no user.
  const his = await newVisitor(browser, app.url)
  await his.page.goto('/reference-data')
  await his.page.getByRole('link', { name: 'Sign in with Keycloak' }).click()
  await signInAtTheProvider(his.page, ben)
  await expect(signInHeading(his.page)).toBeVisible()
  await expect(his.page.getByRole('alert')).toContainText(
    'You signed in at Keycloak as ben, but Keycloak has you in none of the groups that are let in here.',
  )
  await his.context.close()
  await page.reload()
  await expect(userRow(page, ana.name)).toContainText('Engineer')
  await expect(usersCard(page).getByRole('cell', { name: ben.name, exact: true })).toHaveCount(0)
})

test('passwords are kept for administrators once everyone else has a method to sign in with', async ({ page, browser, request, app }) => {
  await addMethod(request)
  const hers = 'a password for dee to sign in with'
  const added = await request.post('/api/administration/users', { data: { name: 'dee', role: 'Engineer', password: hers } })
  expect(added.status(), await added.text()).toBe(201)

  // Whom a password is taken from is said on the line of the password, with who that keeps out.
  await page.goto('/administration/users')
  const password = methodsCard(page).getByRole('row').filter({ hasText: 'The password AbcDw keeps' })
  await expect(password).toContainText('Everyone who has one')
  await password.getByRole('button', { name: 'Change who signs in with a password' }).click()
  const saying = page.getByRole('dialog', { name: 'Who signs in with a password' })
  await expect(saying.getByRole('button', { name: 'Save' })).toBeDisabled()
  await saying.getByRole('radio', { name: /Administrators only/ }).check()
  await expect(saying.getByRole('status')).toContainText('dee has a password and is no administrator.')
  await saying.getByRole('button', { name: 'Save' }).click()
  await expect(saying).toBeHidden()
  await expect(password).toContainText('Administrators only')
  await expect(password).toContainText('1 other user has a password, which is not taken')
  await expect(userRow(page, 'dee')).toContainText('Password not taken')

  // Nobody but an administrator is given a password from then on.
  await usersCard(page).getByRole('button', { name: 'New user' }).click()
  const adding = page.getByRole('dialog', { name: 'New user' })
  await adding.getByLabel('Name', { exact: true }).fill('eve')
  await expect(adding.getByRole('status')).toContainText('Passwords are for administrators in this deployment')
  await expect(adding.getByLabel('Password to sign in with once')).toHaveCount(0)
  await expect(adding.getByRole('button', { name: 'Add user' })).toBeDisabled()
  await adding.getByLabel('Role').selectOption('Administrator')
  await expect(adding.getByLabel('Password to sign in with once')).toBeVisible()
  await adding.getByLabel('Role').selectOption('Consumer')
  await adding.getByLabel('Signs in with').selectOption({ label: 'Keycloak' })
  await expect(adding.getByRole('button', { name: 'Add user' })).toBeEnabled()
  await adding.getByRole('button', { name: 'Cancel' }).click()

  // Someone who is about to sign in is told before they type one. Hers is not taken, and the administrator's is.
  const visitor = await newVisitor(browser, app.url)
  await visitor.page.goto('/reference-data')
  await expect(visitor.page.getByText('or, for administrators, with a password')).toBeVisible()
  await visitor.page.getByLabel('Name').fill('dee')
  await visitor.page.getByLabel('Password').fill(hers)
  await visitor.page.getByRole('button', { name: 'Sign in', exact: true }).click()
  await expect(visitor.page.getByRole('alert')).toContainText('The name or the password is not right')
  await visitor.page.getByLabel('Name').fill(administrator.name)
  await visitor.page.getByLabel('Password').fill(administrator.password)
  await visitor.page.getByRole('button', { name: 'Sign in', exact: true }).click()
  await expect(visitor.page.getByRole('heading', { level: 1, name: 'Reference Data' })).toBeVisible()
  await visitor.context.close()
})
