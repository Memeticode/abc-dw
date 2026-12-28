import type { APIRequestContext } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// The Mapping, Data, and History tabs of an entity and of a population: each is mapped to a
// dataset in a form, its data is then read through the mapping, and its history says what was
// done to it and to its mapping.

/** Sales orders, one row for each, and what is said of them all and by status, worked out beforehand. */
const shop = `
  CREATE SCHEMA shop;
  CREATE TABLE shop.sales_orders (order_id text PRIMARY KEY, status text, amount numeric(12, 2), customer_id integer);
  INSERT INTO shop.sales_orders VALUES ('A-1', 'open', 100.00, 17), ('A-2', 'shipped', 50.50, 17), ('B-3', 'open', 250.00, 18);
  CREATE TABLE shop.sales_orders_cube (cell_id integer PRIMARY KEY, status text, order_count bigint, total_amount numeric(12, 2));
  INSERT INTO shop.sales_orders_cube VALUES (1, NULL, 3, 400.50), (2, 'open', 2, 350.00), (3, 'shipped', 1, 50.50);
`

async function register(request: APIRequestContext, id: string, columns: string[]) {
  const answer = await request.post('/api/data-sources/shop/datasets', {
    data: { id, backingRelation: { schema: 'shop', name: id }, columns },
  })
  expect(answer.status(), await answer.text()).toBe(201)
}

async function define(request: APIRequestContext, path: string, definition: unknown) {
  const answer = await request.put(`/api/semantic${path}`, { data: { definition } })
  expect(answer.status(), await answer.text()).toBe(200)
}

test('an entity and a population are mapped in forms, read through their mappings, and say what was done to them', async ({
  app,
  page,
  request,
}) => {
  test.slow()
  sql(readEnvironment(), shop, app.database)
  expect((await request.post('/api/data-sources', { data: { id: 'shop' } })).status()).toBe(201)
  await register(request, 'sales_orders', ['order_id', 'status', 'amount', 'customer_id'])
  await register(request, 'sales_orders_cube', ['cell_id', 'status', 'order_count', 'total_amount'])
  await define(request, '/entities/customer', {
    id: 'customer',
    name: 'Customer',
    attributeFields: [{ id: 'customer-number', kind: 'integer' }],
    keyFields: ['customer-number'],
  })
  await define(request, '/entities/sales-order', {
    id: 'sales-order',
    name: 'Sales Order',
    attributeFields: [
      { id: 'order-number', kind: 'text' },
      { id: 'status', kind: 'text' },
      { id: 'amount', kind: 'number' },
      { id: 'tags', kind: 'text', forms: ['list'] },
    ],
    relationFields: [{ id: 'customer', target: 'customer' }],
    keyFields: ['order-number'],
  })
  await define(request, '/populations/sales-orders', {
    id: 'sales-orders',
    name: 'Sales Orders',
    comprisedOf: 'sales-order',
    segmentFields: [{ id: 'status', kind: 'text', expression: 'status' }],
    attributeFields: [
      { id: 'order-count', kind: 'integer' },
      { id: 'total-amount', kind: 'number' },
      { id: 'largest', kind: 'number', expression: 'maximum(amount)' },
    ],
  })

  // An entity that is not mapped opens on its definition, and says that it is not mapped on its
  // Mapping tab and on its Entities tab.
  await page.goto('/semantic-layer/entities/sales-order')
  const views = page.getByRole('navigation', { name: 'Views of the entity' })
  await expect(views.getByRole('link')).toHaveText(['Entities', 'Definition', 'Mapping', 'History'])
  await expect(views.getByRole('link', { name: 'Definition' })).toHaveAttribute('aria-current', 'page')
  await views.getByRole('link', { name: 'Entities' }).click()
  await expect(page).toHaveURL(/\/semantic-layer\/entities\/sales-order\?tab=entities$/)
  await expect(page).toHaveTitle('sales-order · Entities · Semantic Layer · AbcDw')
  await expect(page.getByRole('heading', { name: 'There is no mapping to read through' })).toBeVisible()
  await page.getByRole('link', { name: 'Map it' }).click()
  await expect(page).toHaveURL(/\?tab=mapping$/)
  await expect(page.getByText('Sales Order is not mapped yet.')).toBeVisible()

  // Mapped in a form: the dataset is chosen among what can be read, and a field named as a column is has that column.
  await page.getByRole('button', { name: 'Map it to a dataset' }).click()
  let form = page.getByRole('dialog', { name: 'Map of entity sales-order' })
  const datasetOf = async (label: string) =>
    (await form.getByLabel('Dataset').locator('option', { hasText: label }).getAttribute('value'))!
  await expect(form.getByLabel('Column of status')).toBeDisabled()
  await form.getByLabel('Dataset').selectOption(await datasetOf('shop · sales_orders ('))
  await expect(form.getByLabel('Column of status')).toHaveValue('status')
  await expect(form.getByLabel('Column of amount')).toHaveValue('amount')
  await expect(form.getByLabel('Column of order-number')).toHaveValue('')
  await expect(form.getByText('A list or a map cannot be read from a dataset yet.')).toBeVisible()

  // What does not hold together is refused in the server's words: every key field is read, and a column holds what its field is.
  await form.getByRole('button', { name: 'Map entity' }).click()
  await expect(form.getByRole('alert')).toContainText("does not read key field 'order-number'")
  await form.getByLabel('Column of order-number').selectOption('order_id')
  await form.getByLabel('Column of customer', { exact: true }).selectOption('status')
  await form.getByRole('button', { name: 'Map entity' }).click()
  await expect(form.getByRole('alert')).toContainText("'customer'")
  await form.getByLabel('Column of customer', { exact: true }).selectOption('customer_id')
  await form.getByLabel('Why').fill('The orders as the shop keeps them.')
  await form.getByRole('button', { name: 'Map entity' }).click()

  await expect(page.locator('.detail-header')).toContainText('mapped to data')
  await expect(page.getByRole('table', { name: 'Columns of the fields' }).locator('tbody tr')).toHaveText([
    /order-number\s*Text\s*order_id/,
    /status\s*Text\s*status/,
    /amount\s*Number\s*amount/,
    /tags\s*List of text\s*not read/,
    /customer\s*Key of Customer\s*customer_id/,
  ])

  // Its things, read through the mapping, in the order of their key. Now that it is mapped,
  // they are what the entity opens on.
  await views.getByRole('link', { name: 'Entities' }).click()
  await expect(page).toHaveURL(/\/semantic-layer\/entities\/sales-order$/)
  const things = page.getByRole('table', { name: 'The things of Sales Order' })
  await expect(things.locator('thead th')).toHaveText([/order-number\s*key/, 'status', 'amount', 'customer'])
  await expect(things.locator('tbody tr')).toHaveText([/A-1\s*open\s*100\s*17/, /A-2\s*shipped\s*50\.5\s*17/, /B-3\s*open\s*250\s*18/])
  await expect(page.getByText('1–3 of 3 things')).toBeVisible()

  // A field orders them when its heading is chosen: upwards, then downwards, then by the key again.
  const numbers = things.locator('tbody tr td:first-child')
  const amount = things.getByRole('button', { name: 'amount', exact: true })
  await amount.click()
  await expect(numbers).toHaveText(['A-2', 'A-1', 'B-3'])
  await expect(things.locator('thead th').nth(2)).toHaveAttribute('aria-sort', 'ascending')
  await amount.click()
  await expect(numbers).toHaveText(['B-3', 'A-1', 'A-2'])
  await expect(things.locator('thead th').nth(2)).toHaveAttribute('aria-sort', 'descending')

  // They are narrowed by filters on their fields, and counted as what is left. A field that
  // leads to another entity is compared as the key of what it leads to.
  const filter = page.getByRole('form', { name: 'Add a filter' })
  await expect(filter.getByLabel('Column to filter on').locator('option')).toHaveText(['order-number', 'status', 'amount', 'customer'])
  await filter.getByLabel('Column to filter on').selectOption('status')
  await filter.getByLabel('How to compare').selectOption({ label: 'is' })
  await filter.getByLabel('Value to compare with').fill('open')
  await filter.getByRole('button', { name: 'Filter' }).click()
  await expect(numbers).toHaveText(['B-3', 'A-1'])
  await expect(page.getByText('1–2 of 2 things')).toBeVisible()
  await filter.getByLabel('Column to filter on').selectOption('customer')
  await filter.getByLabel('How to compare').selectOption({ label: 'is at least' })
  await filter.getByLabel('Value to compare with').fill('18')
  await filter.getByRole('button', { name: 'Filter' }).click()
  await expect(numbers).toHaveText(['B-3'])
  await expect(page.getByRole('list', { name: 'Filters in force' }).locator('.chip')).toHaveText([/status is “open”/, /customer is at least “18”/])

  // Filters that leave none stay in sight to be taken away, and a value that is none of the field's is refused in words.
  await filter.getByLabel('Column to filter on').selectOption('amount')
  await filter.getByLabel('How to compare').selectOption({ label: 'is greater than' })
  await filter.getByLabel('Value to compare with').fill('1000')
  await filter.getByRole('button', { name: 'Filter' }).click()
  await expect(page.getByRole('heading', { name: 'None meets the filters' })).toBeVisible()
  await page.getByRole('button', { name: 'Remove the filter on amount' }).click()
  await expect(numbers).toHaveText(['B-3'])
  await filter.getByLabel('Value to compare with').fill('a lot')
  await filter.getByRole('button', { name: 'Filter' }).click()
  await expect(page.getByRole('alert')).toContainText("Field 'amount' of entity 'sales-order' cannot take that value.")
  await page.getByRole('button', { name: 'Clear all' }).click()
  await expect(numbers).toHaveText(['B-3', 'A-1', 'A-2'])
  await amount.click()
  await expect(numbers).toHaveText(['A-1', 'A-2', 'B-3'])
  await expect(page.getByText('1–3 of 3 things')).toBeVisible()

  // Its history: what was done to its definition, and to its mapping, with why.
  await views.getByRole('link', { name: 'History' }).click()
  const entries = page.locator('details.revision')
  await expect(entries).toHaveCount(2)
  await expect(entries.nth(1)).toContainText('Registered')
  await expect(entries.nth(1)).toContainText('The orders as the shop keeps them.')
  await expect(entries.nth(1).locator('pre')).toContainText('"field": "order-number"')

  // A population, mapped to the dataset that holds what is said of its members worked out.
  await page.goto('/semantic-layer/populations/sales-orders?tab=mapping')
  await expect(page.getByText('Sales Orders is not mapped yet.')).toBeVisible()
  await page.getByRole('button', { name: 'Map it to a dataset' }).click()
  form = page.getByRole('dialog', { name: 'Map of population sales-orders' })
  await form.getByLabel('Dataset').selectOption(await datasetOf('shop · sales_orders_cube ('))
  await expect(form.getByLabel('Column of segment status')).toHaveValue('status')
  await expect(form.getByLabel('Column of attribute order-count')).toHaveValue('order_count')
  await expect(form.getByLabel('Column of attribute total-amount')).toHaveValue('total_amount')
  // A field has one source: one that is worked out is not read from a dataset too.
  await expect(form.getByText('It is worked out by its expression.')).toBeVisible()
  await form.getByRole('button', { name: 'Map population' }).click()

  await expect(page.getByRole('table', { name: 'Columns of the segments' }).locator('tbody tr')).toHaveText([
    /status\s*Text\s*status\s*an empty column/,
  ])
  await expect(page.getByRole('table', { name: 'Columns of the attribute fields' }).locator('tbody tr')).toHaveText([
    /order-count\s*Integer\s*order_count/,
    /total-amount\s*Number\s*total_amount/,
    /largest\s*Number\s*worked out as maximum\(amount\)/,
  ])

  // What it says of all its members, and of those with one value of a segment: a row of the dataset, looked up.
  const populationViews = page.getByRole('navigation', { name: 'Views of the population' })
  await populationViews.getByRole('link', { name: 'Data' }).click()
  const said = page.getByRole('table', { name: 'What Sales Orders says of these members' })
  await expect(said.locator('tbody tr')).toHaveText([/order-count\s*none\s*3/, /total-amount\s*none\s*400\.5/])
  const members = page.getByRole('group', { name: 'The members to ask about' })
  await expect(members.getByLabel('status').locator('option')).toHaveText(['All', 'open', 'shipped'])
  await members.getByLabel('status').selectOption('open')
  await expect(said.locator('tbody tr')).toHaveText([/order-count\s*none\s*2/, /total-amount\s*none\s*350/])

  // Both are mapped now, which the graph says with a full dot for each.
  await page.goto('/semantic-layer')
  await expect(page.locator('.er-box .mapped-dot.mapped')).toHaveCount(2)

  // The mapping is changed: a row about all members is now said to be marked, which no row of the dataset is.
  await page.goto('/semantic-layer/populations/sales-orders?tab=mapping')
  await page.getByRole('button', { name: 'Change mapping' }).click()
  form = page.getByRole('dialog', { name: 'Change the mapping of population sales-orders' })
  await expect(form.getByLabel('Dataset')).toHaveValue(/sales_orders_cube$/)
  await form.getByLabel('What marks all members in segment status').fill('ALL')
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByRole('table', { name: 'Columns of the segments' }).locator('tbody tr')).toHaveText([
    /status\s*Text\s*status\s*ALL/,
  ])
  await populationViews.getByRole('link', { name: 'Data' }).click()
  await expect(page.getByRole('alert')).toBeVisible()
  await expect(said).toHaveCount(0)

  // The history sets the mapping against what it said before, and shows an expression as it is written.
  await populationViews.getByRole('link', { name: 'History' }).click()
  await expect(page).toHaveTitle('sales-orders · History · Semantic Layer · AbcDw')
  await expect(entries).toHaveCount(3)
  await expect(entries.nth(0).locator('pre')).toContainText('"expression": "maximum(amount)"')
  await expect(entries.nth(1)).toContainText('Changed')
  await expect(entries.nth(1).locator('pre ins')).toContainText('"all": "ALL"')
  await expect(entries.nth(1).getByLabel('Compare with revision 1')).toBeChecked()

  // The mapping is taken away: the population stays, its history stays, and its data can no longer be read.
  await populationViews.getByRole('link', { name: 'Mapping' }).click()
  await page.getByRole('button', { name: 'Remove mapping' }).click()
  const removal = page.getByRole('dialog', { name: 'Remove the mapping of population sales-orders' })
  await removal.getByLabel('Why').fill('The cube is being rebuilt.')
  await removal.getByRole('button', { name: 'Remove mapping' }).click()
  await expect(page.getByText('Sales Orders is not mapped yet.')).toBeVisible()
  await expect(page.locator('.detail-header')).toContainText('not mapped yet')
  await populationViews.getByRole('link', { name: 'History' }).click()
  await expect(entries).toHaveCount(4)
  await expect(entries.nth(1)).toContainText('Removed')
  await expect(entries.nth(1)).toContainText('The cube is being rebuilt.')
  await populationViews.getByRole('link', { name: 'Data' }).click()
  await expect(page.getByRole('heading', { name: 'There is no mapping to read through' })).toBeVisible()

  // Once the things of the entity have a name together, they are counted by it.
  await define(request, '/entities/sales-order', {
    id: 'sales-order',
    name: 'Sales Order',
    attributeFields: [
      { id: 'order-number', kind: 'text' },
      { id: 'status', kind: 'text' },
      { id: 'amount', kind: 'number' },
      { id: 'tags', kind: 'text', forms: ['list'] },
    ],
    relationFields: [{ id: 'customer', target: 'customer' }],
    keyFields: ['order-number'],
    universalPopulation: { name: 'Orders' },
  })
  await page.goto('/semantic-layer/entities/sales-order')
  await expect(page.getByRole('heading', { name: 'Orders', exact: true })).toBeVisible()
  await expect(page.getByText('1–3 of 3 Orders')).toBeVisible()
})
