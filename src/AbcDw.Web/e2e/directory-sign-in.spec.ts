import path from 'node:path'
import type { APIRequestContext, Browser, Page } from '@playwright/test'
import { expect, signedOut, test } from './support/app.ts'
import { containerLabel, docker, repoRoot } from './support/environment.ts'

// Signing in with a sign-in method of the kind Active Directory, against a directory that is
// one: the domain the development environment has, in a container that lasts as long as these
// tests. Someone types the name and the password they have there on the page that signs in.

// One domain for these tests, so they run one after another in one worker.
test.describe.configure({ mode: 'serial' })

/** The image of the domain, built from .dev/seed/directory, where start.sh says who is in it. */
const image = 'abcdw-e2e-directory'
const container = `abcdw-e2e-directory-${process.pid}`

/** Who the domain holds: Ana is in the group of the engineers, Carla in that of the administrators, and Ben in none. */
const ana = { name: 'ana', password: 'ana_dev_only' }
const ben = { name: 'ben', password: 'ben_dev_only' }
const carla = { name: 'carla', password: 'carla_dev_only' }
const finn = { name: 'finn', password: 'finn_dev_only' }

/** The port the domain controller answers encrypted connections on, on this machine, and the certificate of its authority. */
let port = 0
let authority = ''

test.beforeAll(async () => {
  // The image is built the first time, and the domain is made anew in twenty seconds or so.
  test.setTimeout(300_000)
  docker('build', '-q', '-t', image, path.join(repoRoot, '.dev', 'seed', 'directory'))
  docker('run', '-d', '--rm', '--name', container, '--label', containerLabel, '--hostname', 'dc', '-p', '127.0.0.1::636', image)
  port = Number(docker('port', container, '636/tcp').split('\n')[0].split(':').pop())

  for (let attempt = 0; ; attempt++) {
    if (docker('inspect', '-f', '{{.State.Health.Status}}', container) === 'healthy') break
    if (attempt === 120) throw new Error(`The directory did not answer.\n${docker('logs', '--tail', '40', container)}`)
    await new Promise((resolve) => setTimeout(resolve, 1000))
  }

  authority = docker('exec', container, 'cat', '/var/lib/samba/private/tls/ca.pem')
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
const usersSection = (page: Page) => page.getByRole('region', { name: 'Users', exact: true })
const usersCard = (page: Page) =>
  usersSection(page).locator('.connections-part').filter({ has: page.getByRole('heading', { level: 3, name: 'Users', exact: true }) })
const methodsCard = (page: Page) =>
  usersSection(page).locator('.connections-part').filter({ has: page.getByRole('heading', { level: 3, name: 'Sign-in methods' }) })
const userRow = (page: Page, name: string) => usersCard(page).locator('tbody tr').filter({ hasText: name })

/** Adds the method that asks the domain, with the groups that give a role, through the API. */
async function addMethod(request: APIRequestContext) {
  const added = await request.post('/api/administration/sign-in-methods', {
    data: {
      id: 'contoso',
      name: 'Contoso',
      kind: 'ActiveDirectory',
      activeDirectory: { server: '127.0.0.1', port, trustedCertificates: authority },
      whoGetsIn: 'ThoseWithARole',
      groupRoles: [
        { group: 'AbcDw Administrators', role: 'Administrator' },
        { group: 'AbcDw Engineers', role: 'Engineer' },
      ],
    },
  })
  expect(added.status(), await added.text()).toBe(201)
}

/** A browser of its own, in which nobody is signed in. */
async function newVisitor(browser: Browser, baseURL: string) {
  const context = await browser.newContext({ baseURL, storageState: signedOut })
  return { context, page: await context.newPage() }
}

/** Types a name and a password for the method on the page that signs in. */
async function signInWithContoso(page: Page, who: { name: string; password: string }) {
  await page.getByRole('button', { name: 'Sign in with Contoso' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in with Contoso' })).toBeVisible()
  await page.getByLabel('Name').fill(who.name)
  await page.getByLabel('Password').fill(who.password)
  await page.getByRole('button', { name: 'Sign in', exact: true }).click()
}

test('an administrator adds a method for a domain, says what vouches for it, and someone in one of its groups signs in', async ({
  page,
  browser,
  app,
}) => {
  // The method says where the domain controller is. Nothing is said yet of what vouches for its certificate.
  await page.goto('/administration/users')
  await methodsCard(page).getByRole('button', { name: 'New method' }).click()
  const adding = page.getByRole('dialog', { name: 'New sign-in method' })
  await adding.getByRole('radio', { name: /An Active Directory domain/ }).check()

  // A directory is asked with what someone types where they sign in, so the form asks for no client and no secret.
  await expect(adding.getByLabel('Client ID')).toHaveCount(0)
  await expect(adding.getByLabel('Client secret')).toHaveCount(0)
  await expect(adding.getByLabel('Address to give the provider')).toHaveCount(0)
  await adding.getByLabel('ID', { exact: true }).fill('contoso')
  await adding.getByLabel('Name', { exact: true }).fill('Contoso')
  await adding.getByLabel('Domain controller', { exact: true }).fill('127.0.0.1')
  await adding.getByLabel('Port').fill(String(port))
  await adding.getByRole('radio', { name: /Whoever is in a group that gives a role/ }).check()
  await adding.getByLabel('Group 1', { exact: true }).fill('AbcDw Administrators')
  await adding.getByLabel('Role of group 1', { exact: true }).selectOption('Administrator')
  await adding.getByRole('button', { name: 'Another group' }).click()
  await adding.getByLabel('Group 2', { exact: true }).fill('AbcDw Engineers')
  await adding.getByLabel('Role of group 2', { exact: true }).selectOption('Engineer')
  await adding.getByRole('button', { name: 'Add method' }).click()
  await expect(adding).toBeHidden()

  const method = methodsCard(page).getByRole('row').filter({ hasText: 'contoso' })
  await expect(method).toContainText(`127.0.0.1:${port}`)
  await expect(method).toContainText('Active Directory, encrypted from the first byte (LDAPS)')
  await expect(method).toContainText('Its certificate is to be one the host trusts')
  await expect(method).toContainText(/AbcDw Administrators\s*gives Administrator/)

  // Trying it shows the certificate the controller presents, which nothing vouches for yet.
  await method.getByRole('button', { name: 'Try sign-in method Contoso' }).click()
  const trying = page.getByRole('dialog', { name: 'Try sign-in method Contoso' })
  await expect(trying.getByRole('status')).toContainText('The directory answered.')
  await expect(trying).toContainText('abcdw.test')
  await expect(trying).toContainText('CN=AbcDw development directory authority')
  await expect(trying.getByRole('alert')).toContainText('Nobody can sign in with the method yet.')
  const presented = await trying.getByLabel('The certificate it presented').inputValue()
  expect(presented).toContain('-----BEGIN CERTIFICATE-----')
  await trying.locator('footer').getByRole('button', { name: 'Close' }).click()

  // Until something does, the directory is shown nobody's password.
  const early = await newVisitor(browser, app.url)
  await early.page.goto('/reference-data')
  await signInWithContoso(early.page, carla)
  await expect(early.page.getByRole('alert')).toContainText('Contoso cannot be reached right now.')
  await early.context.close()

  // The administrator gives the method that certificate to trust.
  await method.getByRole('button', { name: 'Change sign-in method Contoso' }).click()
  const changing = page.getByRole('dialog', { name: 'Change sign-in method Contoso' })
  await changing.getByLabel('Certificates to trust').fill(presented)
  await changing.getByRole('button', { name: 'Change method' }).click()
  await expect(changing).toBeHidden()
  await expect(method).toContainText('Trusts CN=dc.abcdw.test')
  await method.getByRole('button', { name: 'Try sign-in method Contoso' }).click()
  await expect(trying).toContainText('Something vouches for that certificate')
  await expect(trying.getByRole('alert')).toHaveCount(0)
  await trying.locator('footer').getByRole('button', { name: 'Close' }).click()

  // Carla is in the group of the administrators. She types her name and her password there, and is let in as one.
  const hers = await newVisitor(browser, app.url)
  await hers.page.goto('/administration/users')
  await signInWithContoso(hers.page, carla)
  await expect(usersSection(hers.page)).toBeVisible()
  await expect(features(hers.page).getByText(carla.name, { exact: true })).toBeVisible()
  await expect(userRow(hers.page, carla.name)).toContainText('Administrator')
  await expect(userRow(hers.page, carla.name)).toContainText('Given by their groups at Contoso.')
  await expect(userRow(hers.page, carla.name)).toContainText('when they first signed in')

  // She has no password here to change: the one she typed is the directory's.
  await features(hers.page).getByRole('button', { name: carla.name, exact: true }).click()
  await expect(hers.page.getByRole('menu', { name: 'Your account' }).getByRole('menuitem')).toHaveText(['Sign out'])
  await expect(hers.page.locator('.user-menu-who')).toContainText('signed in with Contoso')
  await hers.context.close()
})

test('someone in none of the groups, a wrong password, and a password that has to be changed are each told what they may know', async ({
  browser,
  request,
  app,
}) => {
  await addMethod(request)
  const visitor = await newVisitor(browser, app.url)
  const page = visitor.page
  await page.goto('/reference-data')

  // A wrong password, and a name nobody has: no more is said than that they were not taken.
  await signInWithContoso(page, { name: ana.name, password: 'not her password' })
  await expect(page.getByRole('alert')).toContainText('The name or the password is not right')
  await expect(features(page)).toHaveCount(0)

  // The right password for an account in none of the groups: said, with the name the directory has for him.
  await page.getByLabel('Name').fill(ben.name)
  await page.getByLabel('Password').fill(ben.password)
  await page.getByRole('button', { name: 'Sign in', exact: true }).click()
  await expect(page.getByRole('alert')).toContainText('You signed in at Contoso as ben, but Contoso has you in none of the groups that are let in here.')

  // The right password, which has to be changed before it is used anywhere.
  await page.getByLabel('Name').fill(finn.name)
  await page.getByLabel('Password').fill(finn.password)
  await page.getByRole('button', { name: 'Sign in', exact: true }).click()
  await expect(page.getByRole('alert')).toContainText('Your password at Contoso has run out, or has to be changed before it is used.')

  // Back to the other ways of signing in, and to the method again: Ana, in whatever capitals, comes in as an engineer.
  await page.getByRole('button', { name: 'Sign in another way' }).click()
  await expect(signInHeading(page)).toBeVisible()
  await signInWithContoso(page, { name: 'ABCDW\\Ana', password: ana.password })
  await expect(page.getByRole('heading', { level: 1, name: 'Reference Data' })).toBeVisible()
  await expect(features(page).getByText(ana.name, { exact: true })).toBeVisible()
  await expect(features(page).getByRole('link')).toHaveText(['Administration', 'Reference Data', 'Data Sources', 'Data Transformation'])
  await visitor.context.close()
})
