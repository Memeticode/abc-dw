import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// A dataset says on its page when the SQL of a transformation or a validation would be refused
// it. Such SQL runs as the role abcdw_engineer, and not as the login AbcDw connects with, which
// is who looks at the dataset here. So a dataset can be as it was registered, and show its
// rows, while nothing a user writes can read it.

test('a dataset says when a transformation cannot read it, and no longer once it can', async ({ app, page, request }) => {
  sql(
    readEnvironment(),
    `CREATE SCHEMA landed;
     CREATE TABLE landed.orders (order_id bigint PRIMARY KEY, amount numeric(12, 2));
     INSERT INTO landed.orders VALUES (1, 10.50);`,
    app.database,
  )
  expect((await request.post('/api/data-sources', { data: { id: 'erp' } })).status()).toBe(201)
  const registered = await request.post('/api/data-sources/erp/datasets', {
    data: { id: 'orders', backingRelation: { schema: 'landed', name: 'orders' }, columns: ['order_id', 'amount'] },
  })
  expect(registered.status()).toBe(201)
  expect((await registered.json()).readRefusal).toBeNull()

  const warning = page.getByRole('alert').filter({ hasText: 'A transformation or a validation cannot read this dataset.' })
  await page.goto('/data-sources/sources/erp/datasets/orders')
  await expect(page.getByRole('heading', { level: 2, name: 'orders' })).toBeVisible()
  await expect(page.getByText('As registered', { exact: true })).toBeVisible()
  await expect(warning).toBeHidden()

  // The consumers, whose role the engineer has, lose the dataset's view, as whoever administers the database can take it.
  sql(readEnvironment(), 'REVOKE SELECT ON source_erp.orders FROM abcdw_consumer', app.database)
  await page.reload()
  await expect(warning).toBeVisible()
  await expect(warning).toContainText('Role abcdw_engineer has not been given source_erp.orders to read.')
  await expect(warning).toContainText('abcdw_consumer')

  // The dataset is as it was registered all the while, and its rows are shown as before.
  await expect(page.getByText('As registered', { exact: true })).toBeVisible()
  await page.getByRole('navigation', { name: 'Views of the dataset' }).getByRole('link', { name: 'Rows' }).click()
  await expect(page.getByRole('cell', { name: '10.5' })).toBeVisible()

  sql(readEnvironment(), 'GRANT SELECT ON source_erp.orders TO abcdw_consumer', app.database)
  await page.getByRole('navigation', { name: 'Views of the dataset' }).getByRole('link', { name: 'Definition' }).click()
  await page.reload()
  await expect(page.getByRole('heading', { level: 2, name: 'orders' })).toBeVisible()
  await expect(warning).toBeHidden()
})
