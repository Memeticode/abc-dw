import type { APIRequestContext } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// The Dependencies tab of a dataset, and that of a source: the transformations that read a
// dataset and those built on them.

/** Registers a transformation of one column, which reads what its SQL names. */
async function registerTransformation(request: APIRequestContext, id: string, sql: string) {
  const answer = await request.post('/api/transformations', {
    data: { id, sql, columns: [{ name: 'order_id', dataKind: 'Int64', isNullable: false }], mergeKeyColumns: ['order_id'] },
  })
  expect(answer.status(), await answer.text()).toBe(201)
}

test('a dataset and its source say which transformations read them and which are built on those', async ({ app, page, request }) => {
  // It goes through the pages of a dataset, a transformation, and the source.
  test.slow()
  sql(
    readEnvironment(),
    `CREATE SCHEMA landed;
     CREATE TABLE landed.orders (order_id bigint PRIMARY KEY, customer text);
     CREATE TABLE landed.customers (customer text PRIMARY KEY);`,
    app.database,
  )
  expect((await request.post('/api/data-sources', { data: { id: 'erp' } })).status()).toBe(201)
  for (const [id, columns] of [['orders', ['order_id', 'customer']], ['customers', ['customer']]] as const) {
    const dataset = await request.post('/api/data-sources/erp/datasets', {
      data: { id, backingRelation: { schema: 'landed', name: id }, columns },
    })
    expect(dataset.status(), await dataset.text()).toBe(201)
  }

  // Sales reads the orders, totals reads sales, and apart reads neither.
  await registerTransformation(request, 'sales', 'SELECT order_id FROM source_erp.orders')
  await registerTransformation(request, 'totals', 'SELECT order_id FROM warehouse.sales')
  await registerTransformation(request, 'apart', 'SELECT CAST(1 AS bigint) AS order_id')

  await page.goto('/data-sources/sources/erp/datasets/orders')
  const views = page.getByRole('navigation', { name: 'Views of the dataset' })
  await expect(views.getByRole('link')).toHaveText(['Definition', 'Rows', 'Dependencies', 'History'])
  await views.getByRole('link', { name: 'Dependencies' }).click()
  await expect(page).toHaveURL(/\/datasets\/orders\?tab=dependencies$/)

  // The drawing is of the dataset, which stands apart, with what is built on it and nothing else.
  const drawing = page.locator('.dependency-graph')
  const box = (label: string) =>
    drawing.locator('.dependency-box').filter({ has: page.locator('.dependency-label', { hasText: new RegExp(`^${label}$`) }) })
  await expect(drawing.locator('.dependency-box')).toHaveCount(3)
  await expect(box('source_erp\\.orders')).toContainClass('own')
  await expect(drawing.locator('.dependency-box.own')).toHaveCount(1)
  await expect(drawing.locator('.dependency-line')).toHaveCount(2)
  await expect(box('apart')).toHaveCount(0)

  // Listed: what reads it itself, and what is reached through that.
  const lists = page.locator('.two-lists > div')
  await expect(lists.nth(0).getByRole('heading')).toHaveText('Read by')
  await expect(lists.nth(0).getByRole('link')).toHaveText(['sales'])
  await expect(lists.nth(1).getByRole('heading')).toHaveText('Built on those')
  await expect(lists.nth(1).getByRole('link')).toHaveText(['totals'])

  // A transformation leads to its own dependencies, which lead back to the dataset.
  await box('sales').click()
  await expect(page).toHaveURL(/\/transformations\/sales\?tab=dependencies$/)
  await page.locator('.two-lists').getByRole('link', { name: 'source_erp.orders' }).click()
  await expect(page).toHaveURL(/\/datasets\/orders$/)

  // A dataset nothing reads says so.
  await page.goto('/data-sources/sources/erp/datasets/customers?tab=dependencies')
  await expect(page.locator('.detail-body')).toContainText('No transformation reads this dataset.')
  await expect(page.locator('.dependency-graph')).toHaveCount(0)

  // The source has the tab between its diagram and its history. It draws the dataset that is read
  // with what is built on it, and none of them stands apart.
  await page.goto('/data-sources/sources/erp')
  const ofSource = page.getByRole('navigation', { name: 'Views of the source' })
  await expect(ofSource.getByRole('link')).toHaveText(['Datasets', 'Diagram', 'Dependencies', 'History'])
  await ofSource.getByRole('link', { name: 'Dependencies' }).click()
  await expect(page).toHaveURL(/\/sources\/erp\?tab=dependencies$/)
  await expect(page).toHaveTitle('erp · Dependencies · Data Sources · AbcDw')
  await expect(drawing.locator('.dependency-box')).toHaveCount(3)
  await expect(drawing.locator('.dependency-box.own')).toHaveCount(0)
  await expect(box('source_erp\\.customers')).toHaveCount(0)

  // Every dataset is listed, the one nothing reads too.
  const rows = page.locator('.detail-body table.grid tbody tr')
  await expect(rows).toHaveCount(2)
  await expect(rows.nth(0).locator('td')).toHaveText(['customers', 'No transformation', ''])
  await expect(rows.nth(1).locator('td')).toHaveText(['orders', 'sales', 'totals'])

  // A dataset leads to its own dependencies, from the list and from the drawing.
  await rows.nth(1).getByRole('link', { name: 'totals' }).click()
  await expect(page).toHaveURL(/\/transformations\/totals\?tab=dependencies$/)
  await page.goBack()
  await box('source_erp\\.orders').click()
  await expect(page).toHaveURL(/\/datasets\/orders\?tab=dependencies$/)
  await expect(box('source_erp\\.orders')).toContainClass('own')
})

test('a source that no transformation reads says so on its Dependencies tab', async ({ app, page, request }) => {
  sql(readEnvironment(), 'CREATE SCHEMA landed; CREATE TABLE landed.orders (order_id bigint PRIMARY KEY);', app.database)
  expect((await request.post('/api/data-sources', { data: { id: 'erp' } })).status()).toBe(201)
  await page.goto('/data-sources/sources/erp?tab=dependencies')
  await expect(page.locator('.detail-body')).toContainText('The source has no datasets yet, so no transformation reads from it.')

  const dataset = await request.post('/api/data-sources/erp/datasets', {
    data: { id: 'orders', backingRelation: { schema: 'landed', name: 'orders' }, columns: ['order_id'] },
  })
  expect(dataset.status(), await dataset.text()).toBe(201)
  await page.reload()
  await expect(page.locator('.detail-body')).toContainText('No transformation reads a dataset of this source.')
  await expect(page.locator('.dependency-graph')).toHaveCount(0)
})
