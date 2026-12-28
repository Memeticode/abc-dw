import type { APIRequestContext, Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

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

/**
 * How long to wait for the page to show what a confirmed change did: the change and the read of
 * the transformation after it, which take seconds each while the other tests run beside it.
 */
const afterChange = { timeout: 15_000 }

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
  await expect(list.getByText('No transformation has that in its ID, its name, its description, or its tags.')).toBeVisible()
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

  await expect(fact(page, 'Description')).toHaveText('Activities with their accounts.\nOne row each.\nClosed accounts too.', afterChange)
})

test('a transformation is given an identity key on the Change form, and renaming it later clears its table', async ({ page, request }) => {
  // It makes two changes and reads the page after each, which takes most of the time a test is given when others run beside it.
  test.slow()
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
  await expect(first).toContainText('sales_key', afterChange)
  await expect(first).toContainText('Identity key')
  await expect(page.locator('.detail-header')).toContainText('revision 2')

  // The history says that the change gave it the key.
  await page.getByRole('navigation', { name: 'Views of the transformation' }).getByRole('link', { name: 'History' }).click()
  await expect(page.locator('.revision').first()).toContainText('the identity key')

  // Once it has the key, the form shows it. Giving it another name clears the table, which the change says first.
  await page.goto('/data-transformation/transformations/sales/change')
  await expect(page.getByRole('checkbox', { name: 'Add identity primary key' })).toBeChecked()
  await expect(page.getByLabel('Column name')).toHaveValue('sales_key')
  await expect(page.getByRole('checkbox', { name: 'Column id is part of the merge key' })).toBeEnabled()
  await page.getByLabel('Column name').fill('sales_number')
  await page.getByRole('button', { name: 'Change…' }).click()
  const clearing = page.getByRole('dialog', { name: 'Change transformation sales' })
  await expect(clearing).toContainText('This change clears tables.')
  await expect(clearing).toContainText(
    'Its table is cleared, because its identity key, sales_key, is renamed sales_number: it holds no rows.',
  )
  await clearing.getByRole('button', { name: 'Change and clear' }).click()
  await expect(page.locator('.detail-header')).toContainText('revision 3', afterChange)

  // It stands as cleared until it is refreshed: in its header, and in the list as what its dot says.
  await expect(page.locator('.detail-header .badge', { hasText: 'Cleared' })).toBeVisible()
  await expect(page.locator('.detail-header')).toContainText('cleared by a change, so its table is empty')
  await expect(page.locator('.toolbar')).toContainText('by a change to it. It has not been refreshed since.')
  await expect(page.getByRole('img', { name: 'Cleared by a change, not refreshed since' })).toBeVisible()

  const read = await (await request.get('/api/transformations/sales')).json()
  expect(read.identityColumn).toBe('sales_number')
  expect(read.problems).toEqual([])

  await page.getByRole('navigation', { name: 'Views of the transformation' }).getByRole('link', { name: 'History' }).click()
  await expect(page.locator('.revision').first()).toContainText('Table cleared')
  await expect(page.locator('.revision').first()).toContainText('so it was cleared and made again')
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
  await expect(indexes.locator('tbody tr')).toHaveText(/customer, id descending/, afterChange)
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
  await expect(indexes).toContainText('Its table has no index beyond the one that keeps its key.', afterChange)

  // The history has an entry for each, which says what the index was ordered by.
  await page.getByRole('navigation', { name: 'Views of the transformation' }).getByRole('link', { name: 'History' }).click()
  const entries = page.locator('.revision')
  await expect(entries.nth(0)).toContainText('Index dropped')
  await expect(entries.nth(0)).toContainText('ordered by customer, id descending')
  await expect(entries.nth(1)).toContainText('Index added')
  await expect(entries.nth(2)).toContainText('Registered')
})

test('constraints are added to a transformation and dropped on its Definition tab, a refresh that breaks one fails, and the history has each', async ({
  app,
  page,
  request,
}) => {
  // It adds two constraints, is refused a third, and refreshes, which takes most of the time a test is given when others run beside it.
  test.slow()
  sql(
    readEnvironment(),
    `CREATE SCHEMA landed;
     CREATE TABLE landed.orders (order_id bigint PRIMARY KEY, customer varchar(20), amount numeric(12, 2));
     INSERT INTO landed.orders VALUES (1, 'acme', 10), (2, 'globex', 20);`,
    app.database,
  )
  expect((await request.post('/api/data-sources', { data: { id: 'erp' } })).status()).toBe(201)
  const dataset = await request.post('/api/data-sources/erp/datasets', {
    data: { id: 'orders', backingRelation: { schema: 'landed', name: 'orders' }, columns: ['order_id', 'customer', 'amount'] },
  })
  expect(dataset.status(), await dataset.text()).toBe(201)
  const registered = await request.post('/api/transformations', {
    data: {
      id: 'sales',
      sql: 'SELECT order_id, customer, amount FROM source_erp.orders',
      columns: [
        { name: 'order_id', dataKind: 'Int64', isNullable: false },
        { name: 'customer', dataKind: 'String', isNullable: true, maxLength: 20 },
        { name: 'amount', dataKind: 'Decimal', isNullable: true, precision: 12, scale: 2 },
      ],
      mergeKeyColumns: ['order_id'],
    },
  })
  expect(registered.status(), await registered.text()).toBe(201)

  // The table is loaded first, so that it has rows for a constraint to be held against.
  const started = await (await request.post('/api/refreshes', { data: { transformationIds: ['sales'] } })).json()
  await expect
    .poll(async () => (await (await request.get(`/api/refreshes/${started.id}`)).json()).status, { timeout: 20_000 })
    .toBe('Succeeded')
  await page.goto('/data-transformation/transformations/sales')
  const constraints = page.locator('.transformation-constraints')

  // To begin with the table has the constraint it came with: its key, which is its merge key.
  await expect(constraints.locator('tbody tr')).toHaveCount(1)
  await expect(constraints.locator('tbody tr').first()).toContainText('Primary key')
  await expect(constraints.locator('tbody tr').first()).toContainText('order_id')

  // Columns that are unique together are picked one under another, with no order to give.
  await constraints.getByRole('button', { name: 'Add a constraint' }).click()
  const form = page.getByRole('dialog', { name: 'Add a constraint' })
  await expect(form.getByRole('button', { name: 'Unique', exact: true })).toHaveAttribute('aria-pressed', 'true')
  await form.getByLabel('Unique column 1', { exact: true }).selectOption('customer')
  await form.getByRole('button', { name: 'Review change' }).click()

  // It is told by what it asks, in what the change is shown to do too.
  const confirming = page.getByRole('dialog', { name: 'Add the constraint that customer is unique' })
  await expect(confirming).toContainText('Keep customer unique in table warehouse.sales')
  await confirming.getByRole('button', { name: 'Add constraint' }).click()
  await expect(constraints.locator('tbody tr')).toHaveCount(2, afterChange)
  await expect(constraints.locator('tbody tr').nth(1)).toContainText('Unique')
  await expect(constraints.locator('tbody tr').nth(1)).toContainText('No two rows hold the same')

  // A check is put together in the form references have for theirs.
  await constraints.getByRole('button', { name: 'Add a constraint' }).click()
  await form.getByRole('button', { name: 'Check', exact: true }).click()
  await form.getByLabel('Column', { exact: true }).selectOption('amount')
  await form.getByLabel('What it asks', { exact: true }).selectOption('GreaterThanOrEqual')
  await form.getByLabel('Value', { exact: true }).fill('0')
  await expect(form).toContainText('Every row: amount is at least 0')
  await expect(form).not.toContainText('edit the column')
  await form.getByRole('button', { name: 'Review change' }).click()
  await page
    .getByRole('dialog', { name: 'Add the constraint that amount is at least 0' })
    .getByRole('button', { name: 'Add constraint' })
    .click()
  await expect(constraints.locator('tbody tr')).toHaveCount(3, afterChange)
  await expect(constraints.locator('tbody tr').nth(2)).toContainText('amount is at least 0')
  await expect(page.locator('.detail-header')).toContainText('revision 1')

  // The names AbcDw made up for them are nowhere on the page.
  const read = await (await request.get('/api/transformations/sales')).json()
  expect(read.constraints).toHaveLength(2)
  for (const constraint of read.constraints) {
    await expect(page.locator('body')).not.toContainText(constraint.name)
  }

  // A constraint that rows of the table break is refused, in words, before it is tried.
  await constraints.getByRole('button', { name: 'Add a constraint' }).click()
  await form.getByRole('button', { name: 'Check', exact: true }).click()
  await form.getByLabel('Column', { exact: true }).selectOption('amount')
  await form.getByLabel('What it asks', { exact: true }).selectOption('GreaterThan')
  await form.getByLabel('Value', { exact: true }).fill('15')
  await form.getByRole('button', { name: 'Review change' }).click()
  const refused = page.getByRole('dialog', { name: 'Add the constraint that amount is more than 15' })
  await expect(refused).toContainText('because 1 row does not meet it')
  await refused.getByRole('button', { name: 'Cancel' }).click()
  await form.getByRole('button', { name: 'Cancel' }).click()

  // A second order of acme comes in. The refresh fails, says why in plain words, and leaves the table as it was.
  sql(readEnvironment(), `INSERT INTO landed.orders VALUES (3, 'acme', 30);`, app.database)
  await page.getByRole('button', { name: 'Refresh…' }).click()
  await page.getByRole('dialog', { name: 'Refresh transformations' }).getByRole('button', { name: 'Refresh 1 transformation' }).click()
  await expect(page.locator('.detail-header .badge', { hasText: 'Failed' })).toBeVisible({ timeout: 20_000 })
  await expect(page.locator('body')).toContainText(
    'It returns rows that hold the same customer, and its table has the constraint that customer is unique.',
  )
  const rows = await (await request.get('/api/transformations/sales/rows?sort=order_id')).json()
  expect(rows.rows.map((row: string[]) => row[0])).toEqual(['1', '2'])

  // The run is shown once it is started. The constraint is dropped on the page of the transformation.
  await page.goto('/data-transformation/transformations/sales')
  await constraints.getByRole('button', { name: 'Drop the constraint that customer is unique' }).click()
  await page
    .getByRole('dialog', { name: 'Drop the constraint that customer is unique' })
    .getByRole('button', { name: 'Drop constraint' })
    .click()
  await expect(constraints.locator('tbody tr')).toHaveCount(2, afterChange)

  // The history has an entry for each, which says what the constraint asked.
  await page.getByRole('navigation', { name: 'Views of the transformation' }).getByRole('link', { name: 'History' }).click()
  const entries = page.locator('.revision')
  await expect(entries.nth(0)).toContainText('Constraint dropped')
  await expect(entries.nth(0)).toContainText('customer is unique')
  await expect(entries.nth(1)).toContainText('Constraint added')
  await expect(entries.nth(1)).toContainText('amount is at least 0')
  await expect(entries.nth(2)).toContainText('Constraint added')
  await expect(entries.nth(2)).toContainText('customer is unique')
  await expect(entries.nth(3)).toContainText('Registered')
})

test('a foreign key to another transformation is added on the Definition tab, and the two then depend on each other on their Dependencies tabs', async ({
  app,
  page,
  request,
}) => {
  test.slow()
  sql(
    readEnvironment(),
    `CREATE SCHEMA landed;
     CREATE TABLE landed.orders (order_id bigint PRIMARY KEY, customer varchar(20) NOT NULL, amount numeric(12, 2));
     INSERT INTO landed.orders VALUES (1, 'acme', 10), (2, 'globex', 20);`,
    app.database,
  )
  expect((await request.post('/api/data-sources', { data: { id: 'erp' } })).status()).toBe(201)
  const dataset = await request.post('/api/data-sources/erp/datasets', {
    data: { id: 'orders', backingRelation: { schema: 'landed', name: 'orders' }, columns: ['order_id', 'customer', 'amount'] },
  })
  expect(dataset.status(), await dataset.text()).toBe(201)
  for (const data of [
    {
      id: 'sales',
      sql: 'SELECT order_id, customer, amount FROM source_erp.orders',
      columns: [
        { name: 'order_id', dataKind: 'Int64', isNullable: false },
        { name: 'customer', dataKind: 'String', isNullable: false, maxLength: 20 },
        { name: 'amount', dataKind: 'Decimal', isNullable: true, precision: 12, scale: 2 },
      ],
      mergeKeyColumns: ['order_id'],
    },
    {
      id: 'customers',
      sql: 'SELECT DISTINCT customer FROM source_erp.orders',
      columns: [{ name: 'customer', dataKind: 'String', isNullable: false, maxLength: 20 }],
      mergeKeyColumns: ['customer'],
    },
  ]) {
    const registered = await request.post('/api/transformations', { data })
    expect(registered.status(), await registered.text()).toBe(201)
  }

  await page.goto('/data-transformation/transformations/sales')
  const constraints = page.locator('.transformation-constraints')
  await constraints.getByRole('button', { name: 'Add a constraint' }).click()
  const form = page.getByRole('dialog', { name: 'Add a constraint' })
  await form.getByRole('button', { name: 'Foreign key', exact: true }).click()

  // Another transformation is picked, and for its key a column of the same kind and size. One of another kind cannot be.
  await form.getByLabel('Refers to', { exact: true }).selectOption({ label: 'customers' })
  const column = form.getByLabel('The column that refers to customer of customers', { exact: true })
  await expect(column.locator('option', { hasText: 'amount' })).toBeDisabled()
  await column.selectOption('customer')
  await form.getByRole('button', { name: 'Review change' }).click()

  const confirming = page.getByRole('dialog', {
    name: "Add the constraint that customer refers to customer of transformation 'customers'",
  })
  await expect(confirming).toContainText('Create a foreign key from customer of table warehouse.sales to customer of table warehouse.customers')
  await expect(confirming).toContainText('This transformation then depends on customers, and is refreshed after it.')
  await confirming.getByRole('button', { name: 'Add constraint' }).click()

  await expect(constraints.locator('tbody tr')).toHaveCount(2, afterChange)
  await expect(constraints.locator('tbody tr').nth(1)).toContainText('Foreign key')
  await expect(constraints.locator('tbody tr').nth(1)).toContainText("customer refers to customer of transformation 'customers'")
  const read = await (await request.get('/api/transformations/sales')).json()
  await expect(page.locator('body')).not.toContainText(read.constraints[0].name)

  // The sales now depend on the customers, which they do not read.
  await page.getByRole('navigation', { name: 'Views of the transformation' }).getByRole('link', { name: 'Dependencies' }).click()
  const dependsOn = page.locator('.two-lists > div').first()
  await expect(dependsOn.getByRole('link', { name: 'customers', exact: true })).toBeVisible()
  await expect(dependsOn).toContainText('(referred to by a foreign key)')
  await page.goto('/data-transformation/transformations/customers?tab=dependencies')
  await expect(page.locator('.two-lists > div').nth(1).getByRole('link', { name: 'sales', exact: true })).toBeVisible()
})

test('the parts of a definition fold away under their headings, and a folded part still takes an addition', async ({ page, request }) => {
  const registered = await request.post('/api/transformations', {
    data: {
      id: 'sales',
      sql: 'SELECT CAST(1 AS bigint) AS id {incremental}',
      incremental: [{ sql: 'WHERE 1 > (SELECT COALESCE(MAX(held.id), 0) FROM warehouse.sales held)' }],
      columns: [{ name: 'id', dataKind: 'Int64', isNullable: false }],
      mergeKeyColumns: ['id'],
    },
  })
  expect(registered.status(), await registered.text()).toBe(201)
  await page.goto('/data-transformation/transformations/sales')
  const part = (title: string) =>
    page.locator('.detail-body details.section').filter({ has: page.getByRole('heading', { name: title, exact: true }) })

  // Each of the five is open at first, and its heading folds it away and brings it back.
  for (const title of ['SQL', 'Incremental SQL', 'Columns', 'Indexes', 'Constraints']) {
    const body = part(title).locator('.section-body')
    await expect(body, title).toBeVisible()
    await part(title).getByRole('heading', { name: title, exact: true }).click()
    await expect(body, title).toBeHidden()
  }
  await part('SQL').getByRole('heading', { name: 'SQL', exact: true }).click()
  await expect(part('SQL').locator('pre.sql-text')).toBeVisible()
  await expect(part('SQL').locator('pre.sql-text')).toHaveText('SELECT CAST(1 AS bigint) AS id {incremental}')

  // Add beside a folded heading opens its form and leaves the part folded.
  await part('Indexes').getByRole('button', { name: 'Add an index' }).click()
  const form = page.getByRole('dialog', { name: 'Add an index' })
  await expect(form).toBeVisible()
  await expect(part('Indexes').locator('.section-body')).toBeHidden()
  await form.getByRole('button', { name: 'Cancel' }).click()
  await part('Constraints').getByRole('button', { name: 'Add a constraint' }).click()
  await expect(page.getByRole('dialog', { name: 'Add a constraint' })).toBeVisible()
  await expect(part('Constraints').locator('.section-body')).toBeHidden()
})
