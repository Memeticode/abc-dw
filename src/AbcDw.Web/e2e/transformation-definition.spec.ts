import type { APIRequestContext, Page } from '@playwright/test'
import { expect, test } from './support/app.ts'

// The name and the description of a transformation: first on its Definition tab, above its SQL,
// while its header keeps to where its rows are published and how far it got; found by the search
// of the list; and kept with their lines by the Change form.

/** Registers a transformation of one column, with a name and a description or without. */
async function registerTransformation(
  request: APIRequestContext,
  id: string,
  name: string | null,
  description: string | null,
) {
  const answer = await request.post('/api/transformations', {
    data: {
      id,
      name,
      description,
      sql: 'SELECT CAST(1 AS bigint) AS id',
      columns: [{ name: 'id', dataKind: 'Int64', isNullable: false }],
      mergeKeyColumns: ['id'],
    },
  })
  expect(answer.status(), await answer.text()).toBe(201)
}

/** What the Definition tab says against one label, such as Name. */
const fact = (page: Page, label: string) =>
  page.locator('.detail-body .facts .values > div').filter({ has: page.locator('dt', { hasText: label }) }).locator('dd')

test('the name and the description of a transformation are on its Definition tab, above its SQL', async ({ page, request }) => {
  await registerTransformation(request, 'enriched', 'Enriched activities', 'Activities with their accounts.\nOne row each.')
  await page.goto('/data-transformation/transformations/enriched')

  const header = page.locator('.detail-header')
  await expect(header.getByRole('heading', { name: 'enriched' })).toBeVisible()
  await expect(header).toContainText('published in warehouse.enriched · revision 1')
  await expect(header).not.toContainText('Enriched activities')
  await expect(header).not.toContainText('Activities with their accounts.')

  await expect(fact(page, 'Name')).toHaveText('Enriched activities')
  // Text of several lines is shown as it was written.
  await expect(fact(page, 'Description')).toHaveText('Activities with their accounts.\nOne row each.')
  await expect(fact(page, 'Description')).toHaveCSS('white-space', 'pre-wrap')

  const facts = await page.locator('.detail-body .facts').boundingBox()
  const sql = await page.getByRole('heading', { name: 'SQL' }).boundingBox()
  expect(facts!.y + facts!.height).toBeLessThan(sql!.y)

  // The other tabs are about other things, and say neither.
  await page.getByRole('link', { name: 'Rows' }).click()
  await expect(page.locator('.facts')).toHaveCount(0)
})

test('a transformation without a name or a description says it has none', async ({ page, request }) => {
  await registerTransformation(request, 'plain', null, null)
  await page.goto('/data-transformation/transformations/plain')

  await expect(fact(page, 'Name')).toHaveText('None')
  await expect(fact(page, 'Description')).toHaveText('None')
  await expect(page.locator('.detail-header')).toContainText('published in warehouse.plain · revision 1')
})

test('the list finds a transformation by the words of its description, and shows it when pointed at', async ({ page, request }) => {
  await registerTransformation(request, 'enriched', 'Enriched activities', 'Activities with their accounts.')
  await registerTransformation(request, 'plain', null, null)
  await page.goto('/data-transformation')
  const list = page.getByRole('complementary', { name: 'Data transformation' })
  const search = list.getByRole('searchbox', { name: 'Find a transformation' })

  await search.fill('ACCOUNTS')
  await expect(list.locator('.pane-list a')).toHaveCount(1)
  const enriched = list.locator('.pane-list a').filter({ hasText: 'enriched' })
  await expect(enriched).toHaveAttribute('title', 'Enriched activities\n\nActivities with their accounts.')

  // Its ID and its name are still found as they were.
  await search.fill('pla')
  await expect(list.locator('.pane-list a').filter({ hasText: 'plain' })).toBeVisible()
  await expect(list.locator('.pane-list a').filter({ hasText: 'plain' })).not.toHaveAttribute('title')
  await search.fill('enriched act')
  await expect(enriched).toBeVisible()
  await search.fill('nothing like it')
  await expect(list.getByText('No transformation has that in its ID, its name, or its description.')).toBeVisible()
})

test('the Change form keeps the lines of a description, and a change to them is kept', async ({ page, request }) => {
  await registerTransformation(request, 'enriched', null, 'Activities with their accounts.\nOne row each.')
  await page.goto('/data-transformation/transformations/enriched/change')

  const description = page.getByLabel('Description')
  await expect(description).toHaveValue('Activities with their accounts.\nOne row each.')
  await description.fill('Activities with their accounts.\nOne row each.\nClosed accounts too.')
  await page.getByRole('button', { name: 'Change…' }).click()
  await page
    .getByRole('dialog', { name: 'Change transformation enriched' })
    .getByRole('button', { name: 'Change', exact: true })
    .click()

  await expect(fact(page, 'Description')).toHaveText('Activities with their accounts.\nOne row each.\nClosed accounts too.')
})

test('a transformation is given an identity key on the Change form, which it then keeps', async ({ page, request }) => {
  await registerTransformation(request, 'sales', null, null)
  await page.goto('/data-transformation/transformations/sales/change')

  // The key is asked for under the columns, and is named after the transformation unless another name is typed.
  const add = page.getByRole('checkbox', { name: 'Add identity primary key' })
  await expect(add).not.toBeChecked()
  await add.check()
  const name = page.getByLabel('Column name')
  await expect(name).toHaveValue('sales_id')

  // It cannot have the name of a column the SQL returns.
  await name.fill('id')
  await expect(page.getByRole('alert').filter({ hasText: 'The SQL returns a column named id' })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Change…' })).toBeDisabled()
  await name.fill('sales_key')

  await page.getByRole('button', { name: 'Change…' }).click()
  const confirming = page.getByRole('dialog', { name: 'Change transformation sales' })
  await expect(confirming).toContainText(
    'Add identity column sales_key to table warehouse.sales and make it the key in place of id, which stays unique',
  )
  await confirming.getByRole('button', { name: 'Change', exact: true }).click()

  // The Definition tab shows it first among the columns, as what it is.
  const first = page.locator('.detail-body table.grid tbody tr').first()
  await expect(first).toContainText('sales_key')
  await expect(first).toContainText('Identity key')
  await expect(page.locator('.detail-header')).toContainText('revision 2')

  // The history says that the change gave it the key.
  await page.getByRole('navigation', { name: 'Views of the transformation' }).getByRole('link', { name: 'History' }).click()
  await expect(page.locator('.revision').first()).toContainText('the identity key')

  // Once it has the key, the form shows it and lets neither it nor its name be changed.
  await page.goto('/data-transformation/transformations/sales/change')
  await expect(page.getByRole('checkbox', { name: 'Add identity primary key' })).toBeChecked()
  await expect(page.getByRole('checkbox', { name: 'Add identity primary key' })).toBeDisabled()
  await expect(page.getByLabel('Column name')).toHaveValue('sales_key')
  await expect(page.getByLabel('Column name')).toBeDisabled()

  const read = await (await request.get('/api/transformations/sales')).json()
  expect(read.identityColumn).toBe('sales_key')
  expect(read.problems).toEqual([])
})

test('an index is added to a transformation and dropped on its Definition tab, and both are in its history', async ({ page, request }) => {
  const registered = await request.post('/api/transformations', {
    data: {
      id: 'sales',
      sql: "SELECT CAST(1 AS bigint) AS id, CAST('acme' AS varchar(20)) AS customer",
      columns: [
        { name: 'id', dataKind: 'Int64', isNullable: false },
        { name: 'customer', dataKind: 'String', isNullable: true, maxLength: 20 },
      ],
      mergeKeyColumns: ['id'],
    },
  })
  expect(registered.status(), await registered.text()).toBe(201)
  await page.goto('/data-transformation/transformations/sales')
  const indexes = page.locator('.transformation-indexes')
  await expect(indexes).toContainText('Its table has no index beyond the one that keeps its key.')

  // The form asks what the index is ordered by, and not whether it is unique: it is not.
  await indexes.getByRole('button', { name: 'Add an index' }).click()
  const form = page.getByRole('dialog', { name: 'Add an index' })
  await expect(form.getByText('Unique')).toHaveCount(0)
  await form.getByLabel('Column 1 of the index').selectOption('customer')
  await form.getByRole('button', { name: 'Another column' }).click()
  await form.getByLabel('Column 2 of the index').selectOption('id')
  await form.getByLabel('Order of column 2').selectOption('descending')
  await form.getByRole('button', { name: 'Review change' }).click()

  // It is told by what it is ordered by, in what the change is shown to do too.
  const confirming = page.getByRole('dialog', { name: 'Add an index on customer, id descending' })
  await expect(confirming).toContainText('Create an index on table warehouse.sales, ordered by customer, id descending')
  await confirming.getByRole('button', { name: 'Add index' }).click()
  await expect(indexes.locator('tbody tr')).toHaveText(/customer, id descending/)
  await expect(page.locator('.detail-header')).toContainText('revision 1')

  // The name AbcDw made up for it is nowhere on the page.
  const read = await (await request.get('/api/transformations/sales')).json()
  expect(read.indexes).toHaveLength(1)
  await expect(page.locator('body')).not.toContainText(read.indexes[0].name)

  await indexes.getByRole('button', { name: 'Drop the index on customer, id descending' }).click()
  await page
    .getByRole('dialog', { name: 'Drop the index on customer, id descending' })
    .getByRole('button', { name: 'Drop index' })
    .click()
  await expect(indexes).toContainText('Its table has no index beyond the one that keeps its key.')

  // The history has an entry for each, which says what the index was ordered by.
  await page.getByRole('navigation', { name: 'Views of the transformation' }).getByRole('link', { name: 'History' }).click()
  const entries = page.locator('.revision')
  await expect(entries.nth(0)).toContainText('Index dropped')
  await expect(entries.nth(0)).toContainText('ordered by customer, id descending')
  await expect(entries.nth(1)).toContainText('Index added')
  await expect(entries.nth(2)).toContainText('Registered')
})
