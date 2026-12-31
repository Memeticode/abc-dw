import type { Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { containerLabel, docker } from '../support/environment.ts'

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

/** Whether the SQL Server's container is there: one that stopped has removed itself. */
const running = () => {
  try {
    return docker('inspect', '-f', '{{.State.Running}}', container).trim() === 'true'
  } catch {
    return false
  }
}

/**
 * Starts the SQL Server and waits until it answers. Now and then SQL Server gives up as it
 * first starts on a machine that is busy, as this one is while every test runs, so it is
 * started again when its container has gone, up to three times.
 */
async function startSqlServer() {
  for (let start = 1; ; start++) {
    try {
      // What is left of one that stopped a moment ago still has the name.
      docker('rm', '-f', container)
    } catch {
      // There was none.
    }

    docker(
      'run', '-d', '--rm',
      '--name', container,
      '--label', containerLabel,
      '-e', 'ACCEPT_EULA=Y',
      '-e', `MSSQL_SA_PASSWORD=${sa}`,
      // Left to itself the server takes up to four fifths of the memory it finds, which a machine that runs the tests does not have.
      '-e', 'MSSQL_MEMORY_LIMIT_MB=2048',
      'mcr.microsoft.com/mssql/server:2025-latest',
    )
    for (let attempt = 0; attempt < 120 && running(); attempt++) {
      try {
        sqlcmd('-Q', 'SELECT 1')
        return
      } catch {
        await new Promise((resolve) => setTimeout(resolve, 1000))
      }
    }

    const stillThere = running()
    if (stillThere || start === 3) {
      const said = stillThere ? docker('logs', '--tail', '40', container) : 'Its container stopped each time it was started.'
      throw new Error(`The SQL Server did not answer.\n${said}`)
    }
  }
}

test.beforeAll(async () => {
  // SQL Server takes twenty seconds or so to start.
  test.setTimeout(600_000)
  await startSqlServer()

  sqlcmd('-Q', `CREATE LOGIN ${reader.login} WITH PASSWORD = '${reader.password}', CHECK_POLICY = OFF; CREATE DATABASE sales;`)
  sqlcmd(
    '-d', 'sales',
    '-Q',
    `CREATE TABLE dbo.Orders (
       OrderId int CONSTRAINT PK_Orders PRIMARY KEY, Customer nvarchar(40) NOT NULL, PlacedAt datetimeoffset NULL);
     INSERT INTO dbo.Orders VALUES (1, N'Müller & Söhne', NULL), (2, N'Acme', NULL);
     CREATE TABLE dbo.OrderLines (
       OrderId int NOT NULL CONSTRAINT FK_OrderLines_Orders REFERENCES dbo.Orders (OrderId) ON DELETE CASCADE,
       Line smallint NOT NULL,
       Quantity int NOT NULL CONSTRAINT CK_OrderLines_Quantity CHECK (Quantity > 0),
       CONSTRAINT PK_OrderLines PRIMARY KEY (OrderId, Line));
     CREATE INDEX IX_OrderLines_Quantity ON dbo.OrderLines (Quantity DESC);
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

/** The view of the Data Sources page that manages connections. */
const part = (page: Page) => page.locator('section[aria-labelledby="connections"]')

test('a SQL Server is connected to, a database of it becomes a source, and a table of it a dataset', async ({
  page,
  request,
}) => {
  test.slow()
  const enabled = await request.post('/api/administration/database/connection-kinds/SqlServer/enable')
  expect(enabled.status(), await enabled.text()).toBe(200)

  await page.goto('/data-sources/connections')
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

test('the definition of a table on a SQL Server has its constraints and indexes, and the diagram its keys', async ({
  page,
  request,
}) => {
  test.slow()

  // The connection, the source, and a dataset for each of the two tables, made through the API.
  const posted = async (path: string, data?: object) => {
    const answer = await request.post(path, { data })
    expect([200, 201], `${path}: ${await answer.text()}`).toContain(answer.status())
  }
  await posted('/api/administration/database/connection-kinds/SqlServer/enable')
  await posted('/api/connections', {
    id: 'sales_server',
    kind: 'SqlServer',
    server: address,
    port: 1433,
    database: 'master',
    login: reader.login,
    password: reader.password,
    encryption: 'Require',
  })
  await posted('/api/data-sources', { id: 'sales', connectionId: 'sales_server', database: 'sales' })
  await posted('/api/data-sources/sales/datasets', {
    id: 'orders',
    backingRelation: { schema: 'dbo', name: 'Orders' },
    columns: ['OrderId', 'Customer'],
  })
  await posted('/api/data-sources/sales/datasets', {
    id: 'order_lines',
    backingRelation: { schema: 'dbo', name: 'OrderLines' },
    columns: ['OrderId', 'Line', 'Quantity'],
  })

  // Read where the table is, and written as SQL Server declares them. The login only reads
  // rows there, so the condition of the check is said to be there and is not shown.
  await page.goto('/data-sources/sources/sales/datasets/order_lines')
  const constraints = page.locator('details.section', { hasText: 'Constraints' }).locator('tbody tr')
  await expect(constraints).toHaveText(
    [
      /CK_OrderLines_Quantity\s*Check\s*Quantity\s*CHECK \(a condition the login sales_reader may not see\)/,
      /FK_OrderLines_Orders\s*Foreign key\s*OrderId\s*refers to\s*dbo\.Orders\s*\(OrderId\)\s*FOREIGN KEY \(\[OrderId\]\) REFERENCES \[dbo\]\.\[Orders\] \(\[OrderId\]\) ON DELETE CASCADE/,
      /PK_OrderLines\s*Primary key\s*OrderId, Line\s*PRIMARY KEY CLUSTERED \(\[OrderId\], \[Line\]\)/,
    ],
    { timeout: 30_000 },
  )
  const indexes = page.locator('details.section', { hasText: 'Indexes' }).locator('tbody tr')
  await expect(indexes).toHaveText([
    /IX_OrderLines_Quantity\s*Quantity DESC\s*No\s*nonclustered/,
    /PK_OrderLines\s*OrderId, Line\s*Yes\s*clustered\s*enforces\s*PK_OrderLines/,
  ])

  // The table a foreign key refers to leads to the dataset that reads it.
  await constraints.nth(1).getByRole('link', { name: 'dbo.Orders' }).click()
  await expect(page).toHaveURL(/\/data-sources\/sources\/sales\/datasets\/orders$/)
  await expect(page.locator('details.section', { hasText: 'Constraints' }).locator('tbody tr')).toHaveText(
    [/PK_Orders\s*Primary key\s*OrderId\s*PRIMARY KEY CLUSTERED \(\[OrderId\]\)/],
    { timeout: 30_000 },
  )

  // The diagram of the source draws the two with their keys and the line between them.
  await page.goto('/data-sources/sources/sales?tab=diagram')
  const drawing = page.getByRole('group', { name: 'The datasets of sales and the foreign keys between them' })
  const box = (title: string) => drawing.locator('.er-box', { has: page.locator('.er-title', { hasText: title }) })
  await expect(drawing.locator('.er-box .er-title')).toHaveCount(2, { timeout: 30_000 })
  await expect(box('order_lines').locator('.er-mark')).toHaveText(['PK FK', 'PK', ''])
  await expect(box('orders').locator('.er-mark')).toHaveText(['PK', ''])
  await expect(drawing.locator('.dependency-line-reach title')).toHaveText([
    'order_lines.OrderId refers to orders.OrderId (FK_OrderLines_Orders)',
  ])
})
