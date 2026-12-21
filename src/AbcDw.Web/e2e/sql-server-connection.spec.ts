import type { Page } from '@playwright/test'
import { expect, test } from './support/app.ts'
import { containerLabel, docker } from './support/environment.ts'

// A connection to a SQL Server, from the PostgreSQL the tests run on, which is made from the
// image in .dev/postgres and so has what reading a SQL Server needs. The SQL Server is a
// container that lasts as long as these tests, reached at its address in Docker's network.

test.describe.configure({ mode: 'serial' })

const container = `abcdw-e2e-sqlserver-${process.pid}`
const sa = 'E2e_sa_only_1'
const reader = { login: 'sales_reader', password: 'Sales_reader_e2e_1' }

/** The SQL Server's address, as the PostgreSQL container reaches it. */
let address = ''

const sqlcmd = (...args: string[]) =>
  docker('exec', container, '/opt/mssql-tools18/bin/sqlcmd', '-C', '-S', 'localhost', '-U', 'sa', '-P', sa, '-b', ...args)

test.beforeAll(async () => {
  // SQL Server takes twenty seconds or so to start.
  test.setTimeout(300_000)
  docker(
    'run', '-d', '--rm',
    '--name', container,
    '--label', containerLabel,
    '-e', 'ACCEPT_EULA=Y',
    '-e', `MSSQL_SA_PASSWORD=${sa}`,
    'mcr.microsoft.com/mssql/server:2025-latest',
  )
  for (let attempt = 0; ; attempt++) {
    try {
      sqlcmd('-Q', 'SELECT 1')
      break
    } catch {
      if (attempt === 120) throw new Error(`The SQL Server did not answer.\n${docker('logs', '--tail', '40', container)}`)
      await new Promise((resolve) => setTimeout(resolve, 1000))
    }
  }

  sqlcmd('-Q', `CREATE LOGIN ${reader.login} WITH PASSWORD = '${reader.password}', CHECK_POLICY = OFF; CREATE DATABASE sales;`)
  sqlcmd(
    '-d', 'sales',
    '-Q',
    `CREATE TABLE dbo.Orders (OrderId int PRIMARY KEY, Customer nvarchar(40) NOT NULL, PlacedAt datetimeoffset NULL);
     INSERT INTO dbo.Orders VALUES (1, N'Müller & Söhne', NULL), (2, N'Acme', NULL);
     CREATE USER ${reader.login} FOR LOGIN ${reader.login};
     ALTER ROLE db_datareader ADD MEMBER ${reader.login};`,
  )
  address = docker('inspect', '-f', '{{.NetworkSettings.IPAddress}}', container)
})

test.afterAll(() => {
  try {
    docker('rm', '-f', container)
  } catch {
    // It was never started, or has gone already.
  }
})

/** The section of the Administration page that manages connections. */
const part = (page: Page) => page.locator('section[aria-labelledby="connection-kinds"]')

test('a SQL Server is connected to, a database of it becomes a source, and a table of it a dataset', async ({
  page,
  request,
}) => {
  test.slow()
  const enabled = await request.post('/api/administration/database/connection-kinds/SqlServer/enable')
  expect(enabled.status(), await enabled.text()).toBe(200)

  await page.goto('/administration/connections')
  await part(page).getByRole('button', { name: 'New connection' }).click()
  const creating = page.getByRole('dialog', { name: 'New connection' })
  await creating.getByLabel('ID').fill('sales_server')
  await creating.getByLabel('Kind').selectOption({ label: 'SQL Server' })

  // What a SQL Server usually has, and the one way this database encrypts a connection to it.
  await expect(creating.getByLabel('Port')).toHaveValue('1433')
  await expect(creating.getByLabel('Connect through database')).toHaveValue('master')
  await expect(creating.getByLabel('Encryption').locator('option')).toHaveText(['Always'])
  await expect(creating.getByText(/encrypts as it is set up on this database's server/)).toBeVisible()

  await creating.getByLabel('Server').fill(address)
  await creating.getByLabel('Login').fill(reader.login)
  await creating.getByLabel('Password').fill(reader.password)
  await creating.getByRole('button', { name: 'Test Connection' }).click()
  await expect(creating.getByText(/It runs SQL Server 2025/)).toBeVisible({ timeout: 30_000 })

  await creating.getByRole('button', { name: 'Review' }).click()
  await page
    .getByRole('dialog', { name: 'Create connection sales_server' })
    .getByRole('button', { name: 'Create connection' })
    .click()
  await expect(creating).toBeHidden()

  // On Data Sources it is a SQL Server, whose databases can become sources.
  await page.goto('/data-sources/connections/sales_server')
  const server = page.locator('.connection-card', { hasText: 'Server' }).first()
  await expect(server.locator('dd')).toHaveText(['SQL Server', address, '1433', /SQL Server 2025/], { timeout: 30_000 })
  const databases = page.locator('.connection-card', { hasText: 'Databases on the server' })
  await databases.locator('li', { hasText: 'sales' }).getByRole('button', { name: 'Add as source' }).click()
  const adding = page.getByRole('dialog').first()
  await adding.getByLabel('ID').fill('sales')
  const created = page.waitForResponse(
    (answer) => answer.request().method() === 'POST' && answer.url().endsWith('/api/data-sources'),
    { timeout: 30_000 },
  )
  await adding.getByRole('button', { name: /Create source/ }).click()
  expect((await created).status()).toBe(201)
  await expect(page.getByRole('heading', { level: 2, name: 'sales' })).toBeVisible()

  // A table of it, looked at before it is registered: its columns, with SQL Server's names for
  // their types, and the one that cannot be read, with why.
  await page.goto('/data-sources/sources/sales/relations/dbo/Orders')
  await expect(page.getByText('nvarchar', { exact: true })).toBeVisible({ timeout: 30_000 })
  await expect(page.getByText('No data kind represents its type, datetimeoffset.')).toBeVisible()

  const registered = await request.post('/api/data-sources/sales/datasets', {
    data: { id: 'orders', backingRelation: { schema: 'dbo', name: 'Orders' }, columns: ['OrderId', 'Customer'] },
  })
  expect(registered.status(), await registered.text()).toBe(201)

  await page.goto('/data-sources/sources/sales/datasets/orders')
  await page.getByRole('navigation', { name: 'Views of the dataset' }).getByRole('link', { name: 'Rows' }).click()
  await expect(page.getByRole('cell', { name: 'Müller & Söhne' })).toBeVisible({ timeout: 30_000 })
  await expect(page.getByRole('cell', { name: 'Acme' })).toBeVisible()
})
