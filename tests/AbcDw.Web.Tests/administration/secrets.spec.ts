import type { Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, requestHeader, sql, startHost, templateDatabase } from '../support/environment.ts'

// The deployment's secrets, under Secrets on the Administration page: kept encrypted under a
// name, never shown again, named by a connection in place of a typed password, and handed on
// when they are given another value.

/** The section of the Administration page that keeps secrets. */
const secrets = (page: Page) => page.locator('section[aria-labelledby="secrets"]')

/** The view that manages connections, which is on the Data Sources page. */
const connections = (page: Page) => page.locator('section[aria-labelledby="connections"]')

/** Goes from one to the other as someone would: by the feature, and then by its heading in the list on the left. */
async function open(page: Page, section: 'Secrets' | 'Connections') {
  const [feature, list] =
    section === 'Secrets'
      ? ['Administration', 'Sections of Administration']
      : ['Data Sources', 'Connections, sources, and datasets']
  await page.getByRole('navigation', { name: 'Features' }).getByRole('link', { name: feature }).click()
  await page.getByRole('complementary', { name: list }).getByRole('link', { name: section, exact: true }).click()
}

test('a secret is kept under a name, is never shown again, and is what a connection signs in with', async ({
  app,
  page,
  request,
}) => {
  const password = readEnvironment().password
  expect((await request.post('/api/administration/database/connection-kinds/Postgres/enable')).status()).toBe(200)
  await page.goto('/administration/secrets')
  await expect(secrets(page).getByText('There is no secret yet.')).toBeVisible()
  await expect(secrets(page).getByText('Kept secrets are encrypted with the key the host was given')).toBeVisible()

  // Kept: typed blind, looked over, and then listed by its name alone.
  await secrets(page).getByRole('button', { name: 'New secret' }).click()
  const creating = page.getByRole('dialog', { name: 'New secret' })
  await creating.getByLabel('Name').fill('erp_reader')
  await expect(creating.getByLabel('Value')).toHaveAttribute('type', 'password')
  await creating.getByLabel('Value').fill(password)
  await creating.getByLabel('Description').fill('The login the ERP is read with.')
  await creating.getByRole('button', { name: 'Review' }).click()
  const keeping = page.getByRole('dialog', { name: 'Keep secret erp_reader' })
  await expect(keeping).toContainText('Insert or update 1 row in table deployment_registry.secret')
  await expect(keeping).not.toContainText(password)
  await keeping.getByRole('button', { name: 'Keep secret' }).click()
  await expect(creating).toBeHidden()

  const row = secrets(page).locator('tbody tr', { hasText: 'erp_reader' })
  await expect(row).toContainText('The login the ERP is read with.')
  await expect(row).toContainText('Kept here, encrypted')
  await expect(row).toContainText('Nothing')
  await expect(row).toContainText('by e2e_admin')
  await expect(page.locator('body')).not.toContainText(password)

  // Nor is it anywhere the API answers, or in the database as it was typed.
  expect(JSON.stringify(await (await request.get('/api/administration/secrets')).json())).not.toContain(password)
  const held = sql(readEnvironment(), "SELECT encode(sealed_value, 'escape') || ' ' || encode(sealed_value, 'hex') FROM deployment_registry.secret", app.database)
  expect(held).not.toContain(password)
  expect(held).not.toContain(Buffer.from(password).toString('hex'))

  // A connection names it in place of a typed password.
  await open(page, 'Connections')
  await connections(page).getByRole('button', { name: 'New connection' }).click()
  const connecting = page.getByRole('dialog', { name: 'New connection' })
  await connecting.getByLabel('ID').fill('erp_server')
  await connecting.getByLabel('Server').fill('localhost')
  await connecting.getByLabel('Login').fill('postgres')
  await connecting.getByLabel('Encryption').selectOption({ label: 'When the server offers it' })
  await connecting.getByRole('button', { name: 'A secret' }).click()
  await expect(connecting.getByLabel('Password')).toHaveCount(0)
  await connecting.getByLabel('Secret', { exact: true }).selectOption('erp_reader')
  await connecting.getByRole('button', { name: 'Test Connection' }).click()
  await expect(connecting.getByText('The server answered.')).toBeVisible()
  await connecting.getByRole('button', { name: 'Review' }).click()
  const making = page.getByRole('dialog', { name: 'Create connection erp_server' })
  await expect(making).toContainText('The password is the value of the secret erp_reader, of which only the name is recorded.')
  await making.getByRole('button', { name: 'Create connection' }).click()
  await expect(connecting).toBeHidden()

  const connection = connections(page).locator('table.connections tbody tr', { hasText: 'erp_server' })
  await expect(connection).toContainText('with secret erp_reader')
  await expect(connection.locator('.badge')).toHaveText('Reachable')
  await open(page, 'Secrets')
  await expect(row).toContainText('erp_server')
  await expect(row.getByRole('button', { name: 'Delete secret erp_reader' })).toBeDisabled()
  expect(await (await request.get('/api/connections/erp_server')).json()).toMatchObject({ passwordSecret: 'erp_reader' })

  // Given another value, it is handed to the connection in the same step, and the form does not show the old one.
  await row.getByRole('button', { name: 'Give secret erp_reader another value' }).click()
  const changing = page.getByRole('dialog', { name: 'Give secret erp_reader another value' }).first()
  await expect(changing.getByLabel('New value')).toHaveValue('')
  await expect(changing.getByLabel('Description')).toHaveValue('The login the ERP is read with.')
  await changing.getByLabel('New value').fill(`${password}-rotated`)
  await changing.getByRole('button', { name: 'Review' }).click()
  const confirming = page.getByRole('dialog', { name: 'Give secret erp_reader another value' }).last()
  await expect(confirming).toContainText('Its new value is passed to the database as the password of connection erp_server')
  await expect(confirming).toContainText('Change link connection_erp_server')
  await expect(confirming).not.toContainText(password)
  await confirming.getByRole('button', { name: 'Change secret' }).click()
  await expect(changing).toBeHidden()

  // The connection can be told to take the secret again, and with a typed password it lets go of it.
  await open(page, 'Connections')
  await connection.getByRole('button', { name: 'Take the secret again for connection erp_server' }).click()
  await page.getByRole('dialog', { name: /Take secret erp_reader again/ }).getByRole('button', { name: 'Take the secret again' }).click()
  await connection.getByRole('button', { name: 'Change connection erp_server' }).click()
  const editing = page.getByRole('dialog', { name: 'Change connection erp_server' }).first()
  await expect(editing.getByRole('button', { name: 'A secret' })).toHaveAttribute('aria-pressed', 'true')
  await expect(editing.getByLabel('Secret', { exact: true })).toHaveValue('erp_reader')
  await editing.getByRole('button', { name: 'A typed password' }).click()
  await editing.getByLabel('New password').fill(password)
  await editing.getByRole('button', { name: 'Review' }).click()
  await page.getByRole('dialog', { name: 'Change connection erp_server' }).last().getByRole('button', { name: 'Change connection' }).click()
  await expect(connection).toContainText('with a typed password')

  await page.goto('/administration/secrets')
  await row.getByRole('button', { name: 'Delete secret erp_reader' }).click()
  await page.getByRole('dialog', { name: 'Delete secret erp_reader' }).getByRole('button', { name: 'Delete secret' }).click()
  await expect(secrets(page).getByText('There is no secret yet.')).toBeVisible()
})

test('outside development a host that was given no key does not start, and says what to give it', async () => {
  // It looks for the key before anything else, so no database is reached.
  const outcome = await startHost(readEnvironment(), 'never_reached', { AbcDw__Secrets__Key: '' }).then(
    async (host) => {
      await host.stop()
      return 'The host started.'
    },
    (refused: Error) => refused.message,
  )

  expect(outcome).toContain('The host stopped as it started')
  expect(outcome).toContain(
    'The host was given no key to encrypt secrets with, and it starts without one only in development.',
  )
  expect(outcome).toContain("'AbcDw:Secrets:Key'")
  expect(outcome).toContain("'AbcDw__Secrets__Key'")
  expect(outcome).toContain("'AbcDw:Secrets:KeyFile'")
})

test('in development a deployment that was given no key says so, and keeps no secret', async ({ browser }) => {
  // A host of its own, started in development without the key the hosts of the other tests
  // have. The empty variable also stands in the way of a key the machine's own user secrets
  // hold, which a host in development reads.
  const environment = readEnvironment()
  const database = `keyless_${Date.now().toString(36)}`
  sql(environment, `CREATE DATABASE "${database}" TEMPLATE "${templateDatabase}"`)
  const host = await startHost(environment, database, {
    AbcDw__Secrets__Key: '',
    ASPNETCORE_ENVIRONMENT: 'Development',
    DOTNET_ENVIRONMENT: 'Development',
  })
  try {
    const page = await browser.newPage({ baseURL: host.url })
    await page.goto('/administration/secrets')

    await expect(secrets(page).getByRole('alert')).toContainText(
      'This deployment has no key to encrypt secrets with, so it keeps none.',
    )
    await expect(secrets(page).getByRole('alert')).toContainText('AbcDw__Secrets__Key')
    await expect(secrets(page).getByRole('button', { name: 'New secret' })).toBeDisabled()

    // Nor does it through the API, and nothing of what was sent is written.
    const refused = await page.request.put('/api/administration/secrets/erp_reader', {
      headers: requestHeader,
      data: { value: 'never-to-be-stored' },
    })
    expect(refused.status()).toBe(409)
    expect(await refused.text()).not.toContain('never-to-be-stored')
    expect(sql(environment, 'SELECT count(*) FROM deployment_registry.secret', database)).toBe('0')
    await page.close()
  } finally {
    await host.stop()
  }
})
