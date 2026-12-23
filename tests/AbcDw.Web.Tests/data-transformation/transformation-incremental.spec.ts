import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// Incremental SQL in the form of a transformation: a tag in the SQL, a box for the piece that
// stands there in an incremental refresh, and the two queries that come of it.

/** A change needs the transformation read again before the page shows it, which can take a moment when other tests run beside it. */
const afterChange = { timeout: 15_000 }

test('a transformation is given incremental SQL in its form, which shows the two queries, and keeps it through a change', async ({ app, page, request }) => {
  // It registers and changes through the form and reads the page after each.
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

  await page.goto('/data-transformation/new')
  await page.getByLabel('ID', { exact: true }).fill('sales')
  const box = page.getByRole('textbox', { name: 'SQL', exact: true })
  const preview = page.getByRole('button', { name: 'Preview' })
  const allow = page.getByRole('checkbox', { name: 'Allow incremental' })
  const fault = (text: string) => page.getByRole('alert').filter({ hasText: text })

  // A tag and the box go together: one without the other is said, and nothing is previewed meanwhile.
  await box.fill('select order_id, customer from source_erp.orders')
  await expect(allow).not.toBeChecked()
  await allow.check()
  await expect(fault('The SQL has no tag yet.')).toBeVisible()
  await expect(preview).toBeDisabled()
  await allow.uncheck()
  await box.fill('select order_id, customer from source_erp.orders {incremental[new]}')
  await expect(fault('{incremental[new]} is not a tag that can be read.')).toBeVisible()
  await box.fill('select order_id, customer from source_erp.orders {incremental}')
  await expect(fault('The SQL has the tag {incremental}. Tick Allow incremental')).toBeVisible()
  await expect(preview).toBeDisabled()

  // Ticked, the tag gets a box for its piece, which has to be written.
  await allow.check()
  await expect(fault('Give the incremental SQL for the tag {incremental}.')).toBeVisible()
  const piece = page.getByRole('textbox', { name: 'Incremental SQL for {incremental}' })
  await piece.fill('where order_id > (select coalesce(max(held.order_id), 0) from warehouse.sales held)')
  await expect(page.getByRole('alert')).toHaveCount(0)
  await expect(preview).toBeEnabled()

  // Laying the SQL out leaves the tag as it stands.
  await page.getByRole('button', { name: 'Format', exact: true }).click()
  await expect(page.locator('.sql-editor').first()).toContainText('SELECT')
  await expect(page.locator('.sql-editor').first()).toContainText('{incremental}')

  // Previewed, the form shows the two queries: the SQL without its tag, and with the piece where the tag is.
  await preview.click()
  const full = page.locator('h3', { hasText: 'Full query' }).locator('+ pre')
  const incremental = page.locator('h3', { hasText: 'Incremental query' }).locator('+ pre')
  await expect(full).toContainText('source_erp.orders')
  await expect(full).not.toContainText('{incremental}')
  await expect(full).not.toContainText('warehouse.sales')
  await expect(incremental).toContainText('where order_id > (select coalesce(max(held.order_id), 0) from warehouse.sales held)')
  await expect(incremental).not.toContainText('{incremental}')

  // Its table is not there yet, so the rows of the incremental query are not offered.
  await expect(page.getByRole('button', { name: 'Run the incremental query for its first rows' })).toHaveCount(0)

  await page.getByRole('checkbox', { name: 'Column order_id is part of the merge key' }).check()
  await page.getByRole('button', { name: 'Register…' }).click()
  const registering = page.getByRole('dialog', { name: 'Register transformation sales' })
  await expect(registering).toContainText('Create or replace view transform.v_increment_sales')
  await registering.getByRole('button', { name: 'Register', exact: true }).click()

  // The Definition tab shows the piece under its tag, and the incremental query when asked.
  const shown = page.locator('.incremental-piece-shown')
  await expect(shown).toContainText('{incremental}', afterChange)
  await expect(shown).toContainText('where order_id > (select coalesce(max(held.order_id), 0) from warehouse.sales held)')
  await page.getByText('The incremental query', { exact: true }).click()
  await expect(page.locator('details.incremental-query pre')).toContainText('warehouse.sales held')

  // The first refresh is a reload, since the table is empty. After it the incremental query returns what is new.
  const started = await (await request.post('/api/refreshes', { data: { transformationIds: ['sales'] } })).json()
  await expect
    .poll(async () => (await (await request.get(`/api/refreshes/${started.id}`)).json()).status, { timeout: 20_000 })
    .toBe('Succeeded')
  sql(readEnvironment(), `INSERT INTO landed.orders VALUES (4, 'hooli');`, app.database)

  // The Change form has the box ticked and the piece in its box, and runs the incremental query against the table.
  await page.goto('/data-transformation/transformations/sales/change')
  await expect(allow).toBeChecked()
  await expect(page.locator('.incremental-piece .sql-editor')).toContainText('warehouse.sales held')
  await page.getByRole('button', { name: 'Run the incremental query for its first rows' }).click()
  await expect(page.getByText('All 1 row the incremental query returns now, against the table as it is.')).toBeVisible()

  // Another piece alone is a change, which the history tells as one to the incremental SQL.
  await page
    .getByRole('textbox', { name: 'Incremental SQL for {incremental}' })
    .fill('where order_id >= (select coalesce(max(held.order_id), 0) from warehouse.sales held)')
  await expect(page.getByRole('button', { name: 'Change…' })).toBeDisabled()
  await preview.click()
  await expect(incremental).toContainText('where order_id >= (')
  await page.getByRole('button', { name: 'Change…' }).click()
  await page.getByRole('dialog', { name: 'Change transformation sales' }).getByRole('button', { name: 'Change', exact: true }).click()
  await expect(page.locator('.detail-header')).toContainText('revision 2', afterChange)
  await expect(page.locator('.incremental-piece-shown')).toContainText('where order_id >= (')

  await page.getByRole('navigation', { name: 'Views of the transformation' }).getByRole('link', { name: 'History' }).click()
  await expect(page.locator('.revision').first()).toContainText('the incremental SQL')
  await expect(page.locator('.revision').first().locator('.incremental-piece-shown ins')).toHaveText('>=')

  // Taking the tag out and unticking the box takes the incremental SQL away.
  await page.goto('/data-transformation/transformations/sales/change')
  await box.fill('select order_id, customer from source_erp.orders')
  await allow.uncheck()
  await preview.click()
  await expect(page.getByRole('heading', { name: 'Incremental query' })).toHaveCount(0)
  await page.getByRole('button', { name: 'Change…' }).click()
  const taking = page.getByRole('dialog', { name: 'Change transformation sales' })
  await expect(taking).toContainText('Drop view transform.v_increment_sales if it exists')
  await taking.getByRole('button', { name: 'Change', exact: true }).click()
  await expect(page.locator('.detail-header')).toContainText('revision 3', afterChange)
  await expect(page.locator('.incremental-piece-shown')).toHaveCount(0)
})
