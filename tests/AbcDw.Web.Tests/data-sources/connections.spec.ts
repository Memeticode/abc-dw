import type { APIRequestContext, Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// Connections to other servers: made, changed, and deleted under Connections, the heading at
// the top of the list of the Data Sources page, and nowhere else, and shown in the tree under
// it with no more than someone who registers sources needs: the kind of server, where it is,
// and its version, and nothing of its login.

/**
 * What a connection to the test's own server is made of. The server is reached as the
 * database reaches itself, so no second server is needed.
 */
const itself = () => ({
  kind: 'Postgres',
  server: 'localhost',
  port: 5432,
  database: 'postgres',
  login: 'postgres',
  password: readEnvironment().password,
})

/** Installs what connections need, which only an administrator does, through the API. */
async function enableConnections(request: APIRequestContext) {
  const answer = await request.post('/api/administration/database/connection-kinds/Postgres/enable')
  expect(answer.status(), await answer.text()).toBe(200)
}

async function createConnection(request: APIRequestContext, id: string) {
  await enableConnections(request)
  const answer = await request.post('/api/connections', { data: { id, ...itself() } })
  expect(answer.status(), await answer.text()).toBe(201)
}

/** The view of the Data Sources page that manages connections. */
const part = (page: Page) => page.locator('section[aria-labelledby="connections"]')

const tree = (page: Page) => page.getByRole('complementary', { name: 'Connections, sources, and datasets' })

test('a connection is made, changed, and deleted under Connections, at the top of the list', async ({ page, request }) => {
  await enableConnections(request)

  // The feature opens on the view the heading at the top of the list stands for, at an address the tab names.
  await page.goto('/data-sources')
  await expect(page).toHaveURL(/\/data-sources\/connections$/)
  await expect(tree(page).getByRole('heading')).toHaveText(['Connections', 'Databases', 'Directories'])
  const heading = tree(page).getByRole('link', { name: 'Connections', exact: true })
  await expect(heading).toHaveAttribute('aria-current', 'page')

  // From something else that is open, the heading leads back to it, and so does the feature in the navigation.
  await tree(page).getByRole('link', { name: 'This database' }).click()
  await expect(page.getByRole('heading', { level: 2, name: 'This database' })).toBeVisible()
  await expect(heading).not.toHaveAttribute('aria-current', 'page')
  await heading.click()
  await expect(page).toHaveURL(/\/data-sources\/connections$/)
  await tree(page).getByRole('link', { name: 'This database' }).click()
  await page.getByRole('navigation', { name: 'Features' }).getByRole('link', { name: 'Data Sources' }).click()
  await expect(page).toHaveURL(/\/data-sources\/connections$/)
  await expect(heading).toHaveAttribute('aria-current', 'page')
  await expect(page).toHaveTitle('Connections · Data Sources · AbcDw')
  await expect(page.getByRole('region', { name: 'Connections', exact: true })).toBeVisible()
  await expect(part(page).getByText('There is no connection yet.')).toBeVisible()

  await part(page).getByRole('button', { name: 'New connection' }).click()
  const creating = page.getByRole('dialog', { name: 'New connection' })
  await creating.getByLabel('ID').fill('erp_server')
  await creating.getByLabel('Server').fill('localhost')
  await creating.getByLabel('Connect through database').fill('postgres')
  await creating.getByLabel('Login').fill('postgres')
  await creating.getByLabel('Password').fill(readEnvironment().password)

  // A new connection is to be encrypted unless whoever makes it says otherwise. The server
  // of the tests offers no encryption, so this one is made to take what the server offers.
  await expect(creating.getByLabel('Encryption')).toHaveValue('Require')
  await creating.getByLabel('Encryption').selectOption({ label: 'When the server offers it' })
  await creating.getByRole('button', { name: 'Review' }).click()
  await page.getByRole('dialog', { name: 'Create connection erp_server' }).getByRole('button', { name: 'Create connection' }).click()
  await expect(creating).toBeHidden()

  // It heads the tree beside the view at once, and opening its own page there leaves the heading.
  await expect(tree(page).getByRole('link', { name: /^erp_server/ })).toBeVisible()

  // It is listed where it was made, with where it goes, as whom, and whether its server answers.
  const row = part(page).locator('table.connections tbody tr', { hasText: 'erp_server' })
  await expect(row).toContainText('PostgreSQL server')
  await expect(row).toContainText('localhost:5432')
  await expect(row).toContainText('postgres')
  await expect(row).toContainText('When the server offers it')
  await expect(row.locator('.badge')).toHaveText('Reachable')
  await expect(row).toContainText(/PostgreSQL \d+/)
  await expect(row).toContainText('None')

  // The password is nowhere on the page, here or after it is changed.
  await expect(page.locator('body')).not.toContainText(readEnvironment().password)
  await row.getByRole('button', { name: 'Change connection erp_server' }).click()
  const changing = page.getByRole('dialog', { name: 'Change connection erp_server' })
  await expect(changing.getByLabel('Server')).toHaveValue('localhost')
  await expect(changing.getByLabel('New password')).toHaveValue('')
  await changing.getByLabel('Server').fill('127.0.0.1')
  await changing.getByRole('button', { name: 'Review' }).click()
  await page.getByRole('dialog', { name: 'Change connection erp_server' }).last().getByRole('button', { name: 'Change connection' }).click()
  await expect(row).toContainText('127.0.0.1:5432')

  // Told to be encrypted always, it no longer reaches a server that offers no encryption,
  // and the list says why. Told to take what the server offers again, it does.
  const reason = part(page).locator('table.connections tr.row-note')
  await row.getByRole('button', { name: 'Change connection erp_server' }).click()
  await expect(changing.getByLabel('Encryption')).toHaveValue('Prefer')
  await changing.getByLabel('Encryption').selectOption({ label: 'Always' })
  await changing.getByRole('button', { name: 'Review' }).click()
  await page.getByRole('dialog', { name: 'Change connection erp_server' }).last().getByRole('button', { name: 'Change connection' }).click()
  await expect(row).toContainText('Always')
  await expect(row.locator('.badge')).toHaveText('Not reachable')
  await expect(reason).toContainText('server does not support SSL, but SSL was required')
  await row.getByRole('button', { name: 'Change connection erp_server' }).click()
  await changing.getByLabel('Encryption').selectOption({ label: 'When the server offers it' })
  await changing.getByRole('button', { name: 'Review' }).click()
  await page.getByRole('dialog', { name: 'Change connection erp_server' }).last().getByRole('button', { name: 'Change connection' }).click()
  await expect(row.locator('.badge')).toHaveText('Reachable')
  await expect(reason).toHaveCount(0)

  // One that a source reads through is not deleted, and one that none reads through is.
  expect(
    (await request.post('/api/data-sources', { data: { id: 'erp', connectionId: 'erp_server', database: 'postgres' } })).status(),
  ).toBe(201)
  await page.reload()
  await expect(row.getByRole('link', { name: 'erp' })).toBeVisible()
  await expect(row.getByRole('button', { name: 'Delete connection erp_server' })).toBeDisabled()
  expect((await request.delete('/api/data-sources/erp')).status()).toBeLessThan(300)
  await page.reload()
  await row.getByRole('button', { name: 'Delete connection erp_server' }).click()
  await page.getByRole('dialog', { name: 'Delete connection erp_server' }).getByRole('button', { name: 'Delete connection' }).click()
  await expect(part(page).getByText('There is no connection yet.')).toBeVisible()
  await expect(tree(page).getByRole('link', { name: /^erp_server/ })).toHaveCount(0)
  expect(await (await request.get('/api/connections')).json()).toEqual([])
})

test('the address connections were managed at on the Administration page leads on, and is no section there', async ({
  page,
}) => {
  await page.goto('/administration/connections')
  await expect(page).toHaveURL(/\/data-sources\/connections$/)
  await expect(page.getByRole('region', { name: 'Connections', exact: true })).toBeVisible()

  await page.goto('/administration')
  const sections = page.getByRole('complementary', { name: 'Sections of Administration' })
  await expect(sections.getByRole('link', { name: 'Engine' })).toBeVisible()
  await expect(sections.getByRole('link', { name: 'Connections' })).toHaveCount(0)
})

test('the tree shows a connection without its login, and its page there manages none', async ({ page, request }) => {
  await createConnection(request, 'erp_server')
  await page.goto('/data-sources')

  // No connection is made from the tree: its heading has no button for it.
  await expect(tree(page).getByRole('heading', { name: 'Databases' })).toBeVisible()
  await expect(tree(page).locator('.list-pane-header').getByRole('button')).toHaveCount(0)
  await expect(tree(page).getByRole('button', { name: /New connection|^New$/ })).toHaveCount(0)

  await tree(page).getByRole('link', { name: 'erp_server' }).click()
  await expect(page.getByRole('heading', { level: 2, name: 'erp_server' })).toBeVisible()

  // Its own page is not where connections are managed, so the heading above the tree is not the one that is open.
  await expect(tree(page).getByRole('link', { name: 'Connections', exact: true })).not.toHaveAttribute('aria-current', 'page')

  // What is said of it: the kind of server, where it is, and its version, and whether it answers.
  const server = page.locator('.connection-card', { hasText: 'Server' }).first()
  await expect(server.locator('dt')).toHaveText(['Kind', 'Server', 'Port', 'Version'])
  await expect(server.locator('dd')).toHaveText(['PostgreSQL server', 'localhost', '5432', /PostgreSQL \d+/])
  await expect(server.locator('.badge')).toHaveText('Reachable')

  // And nothing of how it signs in, nor any way to change or delete it.
  const detail = page.locator('.detail')
  await expect(detail).not.toContainText(/login/i)
  await expect(detail).not.toContainText(/password/i)
  await expect(detail.locator('.detail-header')).not.toContainText('postgres')
  await expect(detail.getByRole('button', { name: /Change connection|Delete connection/ })).toHaveCount(0)

  // A database of its server still becomes a source from here.
  const databases = page.locator('.connection-card', { hasText: 'Databases on the server' })
  await databases.locator('li', { hasText: 'postgres' }).getByRole('button', { name: 'Add as source' }).click()
  const adding = page.getByRole('dialog').first()
  await adding.getByLabel('ID').fill('erp')
  await adding.getByRole('button', { name: /Create source/ }).click()
  await expect(page.getByRole('heading', { level: 2, name: 'erp' })).toBeVisible()
  await expect(tree(page).getByRole('link', { name: /^erp\b/ })).toBeVisible()
})

test('a database that is a source is not offered again, also not through another connection', async ({ page, request }) => {
  await createConnection(request, 'erp_server')
  expect((await request.post('/api/connections', { data: { id: 'second', ...itself() } })).status()).toBe(201)
  expect(
    (await request.post('/api/data-sources', { data: { id: 'erp', connectionId: 'erp_server', database: 'postgres' } })).status(),
  ).toBe(201)

  // The page of either connection leads to the source and has no button to add the database again.
  for (const connection of ['erp_server', 'second']) {
    await page.goto(`/data-sources/connections/${connection}`)
    const row = page.locator('.database-list li').filter({ has: page.getByText('postgres', { exact: true }) })
    await expect(row.getByRole('link', { name: 'erp' })).toBeVisible()
    await expect(row.getByRole('button', { name: 'Add as source' })).toHaveCount(0)
  }

  // Nor does the tree offer it under the second connection, where the other databases are.
  await tree(page).getByRole('button', { name: 'Show the sources and databases of second' }).click()
  await expect(tree(page).getByRole('button', { name: /^Add the database / }).first()).toBeVisible()
  await expect(tree(page).getByRole('button', { name: 'Add the database postgres as a source' })).toHaveCount(0)

  // The form shows it as the source it is, and does not let it be chosen.
  await tree(page).getByRole('button', { name: 'New source on second' }).click()
  const option = page.getByRole('dialog', { name: 'New source' }).getByLabel('Database').locator('option[value="postgres"]')
  await expect(option).toHaveText('postgres (already source erp)')
  await expect(option).toBeDisabled()

  const refused = await request.post('/api/data-sources', {
    data: { id: 'again', connectionId: 'second', database: 'postgres' },
  })
  expect(refused.status()).toBe(409)
  expect(await refused.text()).toContain("already registered as data source 'erp'")
})

test('a table of this database that is a dataset is not offered again, also not to another source', async ({
  app,
  page,
  request,
}) => {
  sql(
    readEnvironment(),
    'CREATE SCHEMA landed; CREATE TABLE landed.orders (id bigint PRIMARY KEY); CREATE TABLE landed.returns (id bigint PRIMARY KEY);',
    app.database,
  )
  for (const id of ['erp', 'crm']) {
    expect((await request.post('/api/data-sources', { data: { id } })).status()).toBe(201)
  }
  const registered = await request.post('/api/data-sources/erp/datasets', {
    data: { id: 'orders', backingRelation: { schema: 'landed', name: 'orders' }, columns: ['id'] },
  })
  expect(registered.status(), await registered.text()).toBe(201)

  await page.goto('/data-sources/sources/crm')
  await page.getByRole('button', { name: 'Register dataset' }).click()
  const table = page.getByRole('dialog', { name: 'Register a dataset of crm' }).getByLabel('Table or view')
  await expect(table.locator('option[value="landed.orders"]')).toHaveText('orders (already dataset erp.orders)')
  await expect(table.locator('option[value="landed.orders"]')).toBeDisabled()
  await expect(table.locator('option[value="landed.returns"]')).toBeEnabled()
  await page.getByRole('button', { name: 'Cancel' }).click()

  await page.getByRole('button', { name: 'Register several', exact: true }).click()
  const several = page.getByRole('dialog', { name: 'Register tables and views of crm' })
  await expect(several.getByRole('checkbox', { name: 'Register landed.returns' })).toBeVisible()
  await expect(several.getByRole('checkbox', { name: 'Register landed.orders' })).toHaveCount(0)

  // Looked at from the other source, the table leads to its dataset and has no button to register it.
  await page.goto('/data-sources/sources/crm/relations/landed/orders')
  await expect(page.locator('.detail-header').getByRole('link', { name: 'erp.orders' })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Register as dataset' })).toHaveCount(0)
})

test('a server that is not reached says why where connections are managed, and only that it was not on its own page', async ({
  page,
  request,
}) => {
  await enableConnections(request)
  const made = await request.post('/api/connections', {
    data: { id: 'gone', ...itself(), server: 'no-such-server.invalid', login: 'reader_of_gone' },
  })
  expect(made.status(), await made.text()).toBe(201)

  await page.goto('/data-sources/connections/gone')
  const detail = page.locator('.detail')
  await expect(detail.locator('.badge').first()).toHaveText('Not reachable', { timeout: 20_000 })
  await expect(detail.getByRole('alert')).toContainText('The server was not reached.')
  await expect(detail).not.toContainText('reader_of_gone')
  await expect(detail).not.toContainText(/could not translate|could not connect/i)

  // Its own page leads to where the reason is said, for someone who is shown that.
  await detail.getByRole('alert').getByRole('link', { name: 'Connections' }).click()
  await expect(page).toHaveURL(/\/data-sources\/connections$/)
  const row = part(page).locator('table.connections tbody tr', { hasText: 'gone' }).first()
  await expect(row.locator('.badge')).toHaveText('Not reachable', { timeout: 20_000 })
  await expect(row).toContainText('reader_of_gone')
  await expect(part(page).getByRole('alert')).toContainText(/The server was not reached\. .+/)
})
