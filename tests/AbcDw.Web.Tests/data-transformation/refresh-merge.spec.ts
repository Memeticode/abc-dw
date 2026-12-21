import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// A refresh leaves a table holding exactly what its input returns: it adds, changes, and deletes
// rows, says how many of each, and has no separate reload.

test('a refresh deletes the rows that left the input, says so, and offers no reload', async ({ app, page, request }) => {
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
    await expect(dialog.getByText(/reload/i)).toHaveCount(0)
    await expect(dialog).toContainText('rows are added, changed, and deleted in one transaction')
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

  // The run says what it did to the table, in its own columns and in the history of runs.
  await expect(page.getByRole('columnheader', { name: 'Deleted' })).toBeVisible()
  await page.goto('/data-transformation')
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
