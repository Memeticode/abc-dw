import path from 'node:path'
import type { APIRequestContext, Browser, Page } from '@playwright/test'
import { expect, signedOut, test } from '../support/app.ts'
import { containerLabel, docker, repoRoot } from '../support/environment.ts'

// Signing in with a sign-in method of the kind Active Directory, against a directory that is
// one: the domain the development environment has, in a container that lasts as long as these
// tests. Someone types the name and the password they have there on the page that signs in. Or
// they type nothing, and the ticket their browser has for being signed in to Windows is read:
// there is no PC of the domain here, so the container makes the ticket a browser on one sends.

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

/** The account of the domain that reads the tickets browsers send, and the secret its password is kept as. */
const service = { account: 'svc-abcdw', password: 'svc-abcdw_dev_only', secret: 'directory_service' }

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

/**
 * Adds the method that asks the domain, with the groups that give a role, through the API. With
 * the Windows sign-in of a PC, it also keeps the secret that holds the password of the account
 * that reads tickets.
 */
async function addMethod(request: APIRequestContext, withWindowsSignIn = false) {
  if (withWindowsSignIn) {
    expect((await request.put(`/api/administration/secrets/${service.secret}`, { data: { value: service.password } })).ok()).toBe(true)
  }

  const added = await request.post('/api/administration/sign-in-methods', {
    data: {
      id: 'contoso',
      name: 'Contoso',
      kind: 'ActiveDirectory',
      secret: withWindowsSignIn ? service.secret : null,
      activeDirectory: {
        server: '127.0.0.1',
        port,
        trustedCertificates: authority,
        serviceAccount: withWindowsSignIn ? service.account : null,
      },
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

/**
 * Answers for whoever sits at a browser that is asked for its Windows ticket and has none. Such a
 * browser asks for a name and a password in a window of its own, over an empty page, and waits.
 * Here that window is cancelled, as someone does who has nothing to type into it, which is when
 * the browser shows what the host answered.
 */
async function cancelWhatTheBrowserAsks(page: Page) {
  const browser = await page.context().newCDPSession(page)
  browser.on('Fetch.requestPaused', (paused) => void browser.send('Fetch.continueRequest', { requestId: paused.requestId }))
  browser.on(
    'Fetch.authRequired',
    (asked) =>
      void browser.send('Fetch.continueWithAuth', { requestId: asked.requestId, authChallengeResponse: { response: 'CancelAuth' } }),
  )
  await browser.send('Fetch.enable', { handleAuthRequests: true, patterns: [{ urlPattern: '*/windows*' }] })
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
  await expect(features(page).getByRole('link')).toHaveText(['Administration', 'Reference Data', 'Data Sources', 'Data Transformation', 'Semantic Layer', 'Reports'])
  await visitor.context.close()
})

test('an administrator has the method take the Windows sign-in of a PC, and trying it says what the domain has of the account', async ({
  page,
  request,
}) => {
  await addMethod(request)
  expect((await request.put(`/api/administration/secrets/${service.secret}`, { data: { value: service.password } })).ok()).toBe(true)

  await page.goto('/administration/users')
  const method = methodsCard(page).getByRole('row').filter({ hasText: 'contoso' })
  await expect(method).toContainText('Takes a name and a password that are typed')
  await method.getByRole('button', { name: 'Change sign-in method Contoso' }).click()
  const changing = page.getByRole('dialog', { name: 'Change sign-in method Contoso' })
  const typed = changing.getByRole('checkbox', { name: /With a name and a password they type here/ })
  const windows = changing.getByRole('checkbox', { name: /With the Windows sign-in of their PC/ })
  const change = changing.getByRole('button', { name: 'Change method' })

  // The way that takes nothing typed asks for an account of the domain, and for the secret that holds its password.
  await expect(typed).toBeChecked()
  await expect(windows).not.toBeChecked()
  await expect(changing.getByLabel('Account that reads tickets')).toHaveCount(0)
  await windows.check()
  await expect(change).toBeDisabled()
  await changing.getByLabel('Account that reads tickets').fill(service.account)
  await expect(change).toBeDisabled()
  await changing.getByLabel('Password of that account').selectOption(service.secret)
  await expect(change).toBeEnabled()

  // The form says what whoever runs the domain registers for the account: the address people reach this host by.
  await expect(changing.getByLabel('Service to register for the account')).toHaveValue('HTTP/127.0.0.1')
  await expect(changing).toContainText(`setspn -S HTTP/127.0.0.1 ${service.account}`)

  // A method takes at least one of the two ways.
  await typed.uncheck()
  await windows.uncheck()
  await expect(changing).toContainText('A method takes at least one of the two.')
  await expect(change).toBeDisabled()
  await typed.check()
  await windows.check()
  await expect(changing.getByLabel('Account that reads tickets')).toHaveValue(service.account)
  await change.click()
  await expect(changing).toBeHidden()
  await expect(method).toContainText(/Windows sign-in of a PC, read as\s*svc-abcdw\s*with the secret\s*directory_service/)

  // Trying it: the directory takes the account, and does not have this address registered as a service of it yet.
  await method.getByRole('button', { name: 'Try sign-in method Contoso' }).click()
  const trying = page.getByRole('dialog', { name: 'Try sign-in method Contoso' })
  await expect(trying.getByRole('heading', { name: 'The Windows sign-in of a PC' })).toBeVisible()
  await expect(trying).toContainText('Yes, with the password the secret holds')
  await expect(trying).toContainText('HTTP/abcdw.abcdw.test, HTTP/localhost')
  await expect(trying.getByRole('alert')).toContainText('The domain does not have HTTP/127.0.0.1 registered as a service of the account')
  await expect(trying.getByRole('alert')).toContainText(`setspn -S HTTP/127.0.0.1 ${service.account}`)
  await trying.locator('footer').getByRole('button', { name: 'Close' }).click()

  // Whoever runs the domain registers it, and trying again says the domain has what it takes.
  docker('exec', container, 'samba-tool', 'spn', 'add', 'HTTP/127.0.0.1', service.account)
  await method.getByRole('button', { name: 'Try sign-in method Contoso' }).click()
  await expect(trying).toContainText('The domain has what it takes')
  await expect(trying.getByRole('alert')).toHaveCount(0)
  await trying.locator('footer').getByRole('button', { name: 'Close' }).click()

  // A secret that holds another password than the account has is said for what it is.
  expect((await request.put(`/api/administration/secrets/${service.secret}`, { data: { value: 'not its password' } })).ok()).toBe(true)
  await method.getByRole('button', { name: 'Try sign-in method Contoso' }).click()
  await expect(trying.getByRole('alert')).toContainText('The directory does not take svc-abcdw with the password the secret directory_service holds')
})

test('someone signed in to Windows comes in with nothing typed, and a browser that has no ticket is told so and can type', async ({
  browser,
  request,
  app,
}) => {
  await addMethod(request, true)
  const visitor = await newVisitor(browser, app.url)
  const page = visitor.page
  await page.goto('/reference-data')

  // The method offers the Windows sign-in of the PC first, and the name and the password under it.
  await page.getByRole('button', { name: 'Sign in with Contoso' }).click()
  const windows = page.getByRole('link', { name: 'Use the Windows sign-in of this PC' })
  await expect(windows).toBeVisible()
  await expect(page.getByText('or type your name and your password')).toBeVisible()

  // This browser is on no PC of the domain and has no ticket to show. It asks for a name and a password in a
  // window of its own, which is cancelled. Then it is sent back to where it was going, is told why, and is
  // shown the method again, where a name and a password can be typed.
  await cancelWhatTheBrowserAsks(page)
  await windows.click()
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in with Contoso' })).toBeVisible()
  await expect(page.getByRole('alert')).toContainText('Your browser did not sign you in with Windows.')
  await expect(page.getByRole('alert')).toContainText('You can type your name and your password below.')
  await expect(page).toHaveURL(/\/reference-data$/)
  await page.getByLabel('Name').fill(ana.name)
  await page.getByLabel('Password').fill(ana.password)
  await page.getByRole('button', { name: 'Sign in', exact: true }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Reference Data' })).toBeVisible()
  await expect(features(page).getByText(ana.name, { exact: true })).toBeVisible()
  await visitor.context.close()

  // Someone who types a name and a password into the browser's own window has the browser answer the older way
  // Windows has of saying who someone is, since it can get no ticket here. That is not taken, and is said as
  // having no ticket.
  const typing = await browser.newContext({
    baseURL: app.url,
    storageState: signedOut,
    httpCredentials: { username: 'someone', password: 'typed into the window of the browser' },
  })
  const typed = await typing.newPage()
  await typed.goto('/api/session/methods/contoso/windows?returnTo=/reference-data')
  await expect(typed.getByRole('heading', { level: 1, name: 'Sign in with Contoso' })).toBeVisible()
  await expect(typed.getByRole('alert')).toContainText('Your browser did not sign you in with Windows.')
  await typing.close()

  // A browser on a PC of the domain answers the host with the ticket the domain gave it. The container stands
  // in for that PC: it makes the ticket such a browser sends for Dee, who is in a group that is in the engineers'.
  const pc = await newVisitor(browser, app.url)
  const ticket = docker('exec', container, 'ticket', 'dee')
  const answer = await pc.context.request.get('/api/session/methods/contoso/windows?returnTo=/reference-data', {
    headers: { Authorization: `Negotiate ${ticket}` },
    maxRedirects: 0,
  })
  expect(answer.status(), await answer.text()).toBe(302)
  expect(answer.headers().location).toBe('/reference-data')
  expect(answer.headers()['www-authenticate']).toMatch(/^Negotiate \S+/)

  // The session that came of it is hers in the browser: the application opens as Dee, an engineer, with nothing typed.
  await pc.page.goto('/reference-data')
  await expect(pc.page.getByRole('heading', { level: 1, name: 'Reference Data' })).toBeVisible()
  await expect(features(pc.page).getByText('dee', { exact: true })).toBeVisible()
  await expect(features(pc.page).getByRole('link')).toHaveText(['Administration', 'Reference Data', 'Data Sources', 'Data Transformation', 'Semantic Layer', 'Reports'])

  // The same ticket shown again lets nobody in: a ticket is taken once.
  const again = await newVisitor(browser, app.url)
  const refused = await again.context.request.get('/api/session/methods/contoso/windows', {
    headers: { Authorization: `Negotiate ${ticket}` },
    maxRedirects: 0,
  })
  expect(refused.status()).toBe(302)
  await again.page.goto('/')
  await expect(again.page.getByRole('alert')).toContainText('Contoso did not confirm who you are')
  await again.context.close()
  await pc.context.close()
})
