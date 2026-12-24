import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// A refresh of a transformation without incremental SQL leaves its table holding exactly what
// its input returns, whichever type is asked: it adds, changes, and deletes rows, and says how
// many of each. One with incremental SQL is refreshed incrementally unless a reload is asked for.

test('a refresh of a transformation without incremental SQL deletes the rows that left the input, and says so', async ({ app, page, request }) => {
  sql(
    readEnvironment(),
    `CREATE SCHEMA landed;
     CREATE TABLE landed.orders (order_id bigint PRIMARY KEY, customer text);
     INSERT INTO landed.orders VALUES (1, 'acme'), (2, 'globex'), (3, 'initech');`,
    app.database,
  )
  expect((await request.post('/api/data-sources', { data: { id: 'erp' } })).status()).toBe(201)
  const dataset = await request.post('/api/data-sources/erp/datasets', {
    data: { id: 'orders', backingRelation: { schema: 'landed', name: 'orders' }, columns: ['order_id', 'customer'] },
  })
  expect(dataset.status(), await dataset.text()).toBe(201)
  const registered = await request.post('/api/transformations', {
    data: {
      id: 'sales',
      sql: 'SELECT order_id, customer FROM source_erp.orders',
      columns: [
        { name: 'order_id', dataKind: 'Int64', isNullable: false },
        { name: 'customer', dataKind: 'String', isNullable: true },
      ],
      mergeKeyColumns: ['order_id'],
    },
  })
  expect(registered.status(), await registered.text()).toBe(201)

  /** Starts a refresh of the transformation from its page and waits for the run to end. */
  const refresh = async () => {
    await page.goto('/data-transformation/transformations/sales')
    await page.getByRole('button', { name: 'Refresh…' }).click()
    const dialog = page.getByRole('dialog', { name: 'Refresh transformations' })
    await expect(dialog.getByText('Include downstream')).toBeVisible()

    // The dialog asks for the type, and offers an incremental refresh first.
    await expect(dialog.getByRole('radio', { name: /^Incremental/ })).toBeChecked()
    await expect(dialog.getByRole('radio', { name: /^Reload/ })).not.toBeChecked()
    await expect(dialog).toContainText('a table is changed in one transaction')
    await dialog.getByRole('button', { name: 'Refresh 1 transformation' }).click()
    await expect(page.locator('.detail-header .badge', { hasText: 'Succeeded' })).toBeVisible({ timeout: 20_000 })
  }

  await refresh()

  // Order 1 changes, order 2 leaves the input, and order 4 is new.
  sql(
    readEnvironment(),
    `DELETE FROM landed.orders WHERE order_id = 2;
     UPDATE landed.orders SET customer = 'ACME' WHERE order_id = 1;
     INSERT INTO landed.orders VALUES (4, 'hooli');`,
    app.database,
  )
  await refresh()

  // The run says what it did to the table, in its own columns and in the history of runs. It was
  // asked to refresh incrementally, and reloaded the table, which has no incremental SQL.
  await expect(page.getByRole('columnheader', { name: 'Deleted' })).toBeVisible()
  await expect(page.locator('.detail-header .badge', { hasText: 'Incremental' })).toBeVisible()
  await expect(page.getByRole('columnheader', { name: 'Load' })).toBeVisible()
  await expect(page.locator('tbody tr', { hasText: 'sales' }).getByTitle('It was reloaded because it has no incremental SQL.')).toHaveText('Reload')
  await page.goto('/data-transformation/runs')
  await expect(page.getByRole('columnheader', { name: 'Transformations', exact: true })).toBeVisible()
  await expect(page.getByRole('columnheader', { name: 'Type' })).toBeVisible()
  await expect(page.locator('tbody tr').first()).toContainText(/Single\s*Incremental/)
  await expect(page.locator('tbody tr').first()).toContainText(/3\s*→\s*(to)?\s*3 rows/)
  await expect(page.locator('tbody tr').first()).toContainText('1 added, 1 changed, 1 deleted')

  const rows = await (await request.get('/api/transformations/sales/rows?sort=order_id')).json()
  // A 64-bit number is given as text.
  expect(rows.rows).toEqual([
    ['1', 'ACME'],
    ['3', 'initech'],
    ['4', 'hooli'],
  ])
})

test('a transformation with incremental SQL is refreshed incrementally until a reload is asked for', async ({ app, page, request }) => {
  test.slow()
  sql(
    readEnvironment(),
    `CREATE SCHEMA landed;
     CREATE TABLE landed.orders (order_id bigint PRIMARY KEY, customer text);
     INSERT INTO landed.orders VALUES (1, 'acme'), (2, 'globex'), (3, 'initech');`,
    app.database,
  )
  expect((await request.post('/api/data-sources', { data: { id: 'erp' } })).status()).toBe(201)
  const dataset = await request.post('/api/data-sources/erp/datasets', {
    data: { id: 'orders', backingRelation: { schema: 'landed', name: 'orders' }, columns: ['order_id', 'customer'] },
  })
  expect(dataset.status(), await dataset.text()).toBe(201)

  // Its incremental SQL keeps to the orders after the newest one its table holds.
  const registered = await request.post('/api/transformations', {
    data: {
      id: 'sales',
      sql: 'SELECT order_id, customer FROM source_erp.orders {incremental}',
      incremental: [{ sql: 'WHERE order_id > (SELECT COALESCE(MAX(held.order_id), 0) FROM warehouse.sales held)' }],
      columns: [
        { name: 'order_id', dataKind: 'Int64', isNullable: false },
        { name: 'customer', dataKind: 'String', isNullable: true },
      ],
      mergeKeyColumns: ['order_id'],
    },
  })
  expect(registered.status(), await registered.text()).toBe(201)

  /** Starts a refresh of the transformation from its page, of the type given, and waits for the run to end. */
  const refresh = async (type: 'Incremental' | 'Reload') => {
    await page.goto('/data-transformation/transformations/sales')
    await page.getByRole('button', { name: 'Refresh…' }).click()
    const dialog = page.getByRole('dialog', { name: 'Refresh transformations' })
    await dialog.getByRole('radio', { name: new RegExp(`^${type}`) }).check()
    await dialog.getByRole('button', { name: 'Refresh 1 transformation' }).click()
    await expect(page.locator('.detail-header .badge', { hasText: 'Succeeded' })).toBeVisible({ timeout: 20_000 })
    await expect(page.locator('.detail-header .badge', { hasText: type })).toBeVisible()
  }
  const load = page.locator('tbody tr', { hasText: 'sales' }).locator('td').nth(3)
  const orders = async () =>
    ((await (await request.get('/api/transformations/sales/rows?sort=order_id')).json()).rows as string[][]).map((row) => row[0])

  // The first time its table is empty, so it is reloaded, and the run says why.
  await refresh('Incremental')
  await expect(load).toHaveText(/Reload\s*·\s*its table was empty/)
  expect(await orders()).toEqual(['1', '2', '3'])

  // Order 2 leaves the source and order 4 is new. Incrementally, the new one is added and nothing is deleted.
  sql(readEnvironment(), `DELETE FROM landed.orders WHERE order_id = 2; INSERT INTO landed.orders VALUES (4, 'hooli');`, app.database)
  await refresh('Incremental')
  await expect(load).toHaveText('Incremental')
  expect(await orders()).toEqual(['1', '2', '3', '4'])

  // A reload brings the table to what the source holds.
  await refresh('Reload')
  await expect(load).toHaveText('Reload')
  expect(await orders()).toEqual(['1', '3', '4'])

  // The history of runs says how each was asked to refresh, the newest first.
  await page.goto('/data-transformation/runs')
  await expect(page.locator('tbody tr td:nth-child(4)')).toHaveText(['Reload', 'Incremental', 'Incremental'])
})
