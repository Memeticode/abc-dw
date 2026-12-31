import type { APIRequestContext } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// Where a population is read from: it names its dataset and the column of each field in the
// same form that defines it, its entities are then read from there, and its history says what
// was done to it and to where it is read from.

/** Sales orders, one row for each, and the customers they are of. */
const shop = `
  CREATE SCHEMA shop;
  CREATE TABLE shop.sales_orders (order_id text PRIMARY KEY, status text, amount numeric(12, 2), customer_id integer);
  INSERT INTO shop.sales_orders VALUES ('A-1', 'open', 100.00, 17), ('A-2', 'shipped', 50.50, 17), ('B-3', 'open', 250.00, 18);
  CREATE TABLE shop.customers (customer_id integer PRIMARY KEY, name text);
  INSERT INTO shop.customers VALUES (17, 'Zenith'), (18, 'Bolt');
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

test('a population says where it is read from in its one form, is read from there, and says what was done to it', async ({
  app,
  page,
  request,
}) => {
  test.slow()
  sql(readEnvironment(), shop, app.database)
  expect((await request.post('/api/data-sources', { data: { id: 'shop' } })).status()).toBe(201)
  await register(request, 'sales_orders', ['order_id', 'status', 'amount', 'customer_id'])
  await register(request, 'customers', ['customer_id', 'name'])
  // A customer is read from its own dataset, and its name stands for it where it is shown.
  const customers = await request.put('/api/semantic/populations/customers', {
    data: {
      definition: {
        singularId: 'customer',
        pluralId: 'customers',
        singularName: 'Customer',
        pluralName: 'Customers',
        entityAttributeFields: [
          { id: 'customer-number', kind: 'integer' },
          { id: 'name', kind: 'text' },
        ],
        keyFields: ['customer-number'],
        representationField: 'name',
      },
      mapping: {
        population: 'customers',
        core: {
          dataset: { schema: 'source_shop', name: 'customers' },
          fields: [
            { field: 'customer-number', column: { name: 'customer_id' } },
            { field: 'name', column: { name: 'name' } },
          ],
        },
      },
    },
  })
  expect(customers.status(), await customers.text()).toBe(200)
  // The sales orders have no name together yet, so they go by their plural ID.
  await define(request, '/populations/sales-orders', {
    singularId: 'sales-order',
    pluralId: 'sales-orders',
    singularName: 'Sales Order',
    entityAttributeFields: [
      { id: 'order-number', kind: 'text' },
      { id: 'status', kind: 'text' },
      { id: 'amount', kind: 'number' },
      { id: 'tags', kind: 'text', forms: ['list'] },
    ],
    entityRelationFields: [{ id: 'customer', target: 'customer' }],
    keyFields: ['order-number'],
  })

  // A population that names no dataset opens on its definition, and says so there and on its Entities tab.
  await page.goto('/semantic-layer/populations/sales-orders')
  const views = page.getByRole('navigation', { name: 'Views of the population' })
  await expect(views.getByRole('link')).toHaveText(['Entities', 'Definition', 'History'])
  await expect(views.getByRole('link', { name: 'Definition' })).toHaveAttribute('aria-current', 'page')
  await views.getByRole('link', { name: 'Entities' }).click()
  await expect(page).toHaveURL(/\/semantic-layer\/populations\/sales-orders\?tab=entities$/)
  await expect(page).toHaveTitle('sales-orders · Entities · Semantic Layer · AbcDw')
  await expect(page.getByRole('heading', { name: 'There is no dataset to read from' })).toBeVisible()
  await page.getByRole('link', { name: 'its definition' }).click()
  await expect(page).toHaveURL(/\?tab=definition$/)
  await expect(page.getByText('It is not read from a dataset yet')).toBeVisible()

  // What it is and where it is read from are one form: the dataset is chosen among what can be read, and a
  // field named as a column is has that column.
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  let form = page.getByRole('dialog', { name: 'Change population sales-orders' })
  const datasetOf = async (label: string) =>
    (await form.getByLabel('Dataset', { exact: true }).locator('option', { hasText: label }).getAttribute('value'))!
  await expect(form.getByLabel('Column of entity field 2')).toBeDisabled()
  await form.getByLabel('Dataset', { exact: true }).selectOption(await datasetOf('shop · sales_orders ('))
  await expect(form.getByLabel('Column of entity field 2')).toHaveValue('status')
  await expect(form.getByLabel('Column of entity field 3')).toHaveValue('amount')
  await expect(form.getByLabel('Column of entity field 1')).toHaveValue('')
  await expect(form.getByText('A list or a map is not read yet')).toBeVisible()
  // A relation is read from the column that holds the key of what it leads to, which links it to that population's dataset.
  await expect(form.getByText(', the dataset of Customers')).toBeVisible()

  // What does not hold together is refused in the server's words: every key field is read, and a column holds what its field is.
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(form.getByRole('alert')).toContainText("does not read key field 'order-number'")
  await form.getByLabel('Column of entity field 1').selectOption('order_id')
  await form.getByLabel('Column of entity field 5').selectOption('status')
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(form.getByRole('alert')).toContainText("'customer'")
  await form.getByLabel('Column of entity field 5').selectOption('customer_id')
  await form.getByLabel('Why').fill('The orders as the shop keeps them.')
  await form.getByRole('button', { name: 'Save changes' }).click()

  // The definition says both: each field with its type, what it holds, and where it comes from.
  await expect(page.locator('.detail-header')).toContainText('mapped to data')
  await expect(page).toHaveURL(/\?tab=definition$/)
  await expect(page.getByText(/Read from\s*source_shop\.sales_orders/)).toBeVisible()
  await expect(page.getByRole('table', { name: 'Entity fields' }).locator('tbody tr')).toHaveText([
    /order-number\s*none\s*Attribute\s*Text\s*column\s*order_id/,
    /status\s*none\s*Attribute\s*Text\s*column\s*status/,
    /amount\s*none\s*Attribute\s*Number\s*column\s*amount/,
    /tags\s*none\s*Attribute\s*List of text\s*a list or a map is not read yet/,
    /customer\s*none\s*Relation\s*Customer\s*column\s*customer_id\s*linked to\s*source_shop\.customers, the dataset of Customers/,
  ])

  // Its entities, read through the mapping, in the order of their key. Now that it is mapped,
  // they are what the population opens on.
  await views.getByRole('link', { name: 'Entities' }).click()
  await expect(page).toHaveURL(/\/semantic-layer\/populations\/sales-orders$/)
  const things = page.getByRole('table', { name: 'The entities of sales-orders' })
  // They are asked for as a query of the semantic layer. The customer of an order is shown by what
  // stands for a customer, its name, with its key at hand.
  await expect(things.locator('thead th')).toHaveText([/order-number\s*key/, 'status', 'amount', /customer\s*name/])
  await expect(things.locator('tbody tr')).toHaveText([/A-1\s*open\s*100\s*Zenith/, /A-2\s*shipped\s*50\.5\s*Zenith/, /B-3\s*open\s*250\s*Bolt/])
  await expect(things.locator('tbody tr').first().locator('td').last()).toHaveAttribute('title', 'Key 17')
  await expect(page.getByText('1–3 of 3 entities')).toBeVisible()

  // A field orders them when its heading is chosen: upwards, then downwards, then by the key again.
  const numbers = things.locator('tbody tr td:first-child')
  const amount = things.getByRole('button', { name: 'amount', exact: true })
  await amount.click()
  await expect(numbers).toHaveText(['A-2', 'A-1', 'B-3'])
  await expect(things.locator('thead th').nth(2)).toHaveAttribute('aria-sort', 'ascending')
  await amount.click()
  await expect(numbers).toHaveText(['B-3', 'A-1', 'A-2'])
  await expect(things.locator('thead th').nth(2)).toHaveAttribute('aria-sort', 'descending')

  // A field that leads to another entity is ordered by what stands for that one: Bolt comes before Zenith.
  const customer = things.getByRole('button', { name: /^customer/ })
  await customer.click()
  await expect(numbers).toHaveText(['B-3', 'A-1', 'A-2'])
  await customer.click()
  await customer.click()
  await amount.click()
  await amount.click()
  await expect(numbers).toHaveText(['B-3', 'A-1', 'A-2'])

  // They are narrowed by filters on their fields, and counted as what is left. A field that
  // leads to another entity is searched by what stands for the one it leads to.
  const filter = page.getByRole('form', { name: 'Add a filter' })
  await expect(filter.getByLabel('Column to filter on').locator('option')).toHaveText(['order-number', 'status', 'amount', 'customer'])
  await filter.getByLabel('Column to filter on').selectOption('status')
  await filter.getByLabel('How to compare').selectOption({ label: 'is' })
  await filter.getByLabel('Value to compare with').fill('open')
  await filter.getByRole('button', { name: 'Filter' }).click()
  await expect(numbers).toHaveText(['B-3', 'A-1'])
  await expect(page.getByText('1–2 of 2 entities')).toBeVisible()
  await filter.getByLabel('Column to filter on').selectOption('customer')
  await filter.getByLabel('How to compare').selectOption({ label: 'contains' })
  await filter.getByLabel('Value to compare with').fill('BOL')
  await filter.getByRole('button', { name: 'Filter' }).click()
  await expect(numbers).toHaveText(['B-3'])
  await expect(page.getByRole('list', { name: 'Filters in force' }).locator('.chip')).toHaveText([/status is “open”/, /customer contains “BOL”/])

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
  await expect(page.getByRole('alert')).toContainText("The function 'greater-than' cannot set Number beside Text.")
  await page.getByRole('button', { name: 'Clear all' }).click()
  await expect(numbers).toHaveText(['B-3', 'A-1', 'A-2'])
  await amount.click()
  await expect(numbers).toHaveText(['A-1', 'A-2', 'B-3'])
  await expect(page.getByText('1–3 of 3 entities')).toBeVisible()

  // Its history: what was done to its definition, and to its mapping, with why.
  await views.getByRole('link', { name: 'History' }).click()
  const entries = page.locator('details.revision')
  await expect(entries).toHaveCount(2)
  await expect(entries.nth(1)).toContainText('Registered')
  await expect(entries.nth(1)).toContainText('The orders as the shop keeps them.')
  await expect(entries.nth(1).locator('pre')).toContainText('"field": "order-number"')

  // Both populations are read from datasets now, which the graph says with a full dot for each.
  await page.goto('/semantic-layer')
  await expect(page.locator('.er-box .mapped-dot.mapped')).toHaveCount(2)

  // Where it is read from is changed in the same form: the status is no longer read. The history sets the mapping
  // against what it said before.
  await page.goto('/semantic-layer/populations/sales-orders?tab=definition')
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  form = page.getByRole('dialog', { name: 'Change population sales-orders' })
  await expect(form.getByLabel('Dataset', { exact: true })).toHaveValue(/sales_orders$/)
  await form.getByLabel('Column of entity field 2').selectOption('')
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByRole('table', { name: 'Entity fields' }).locator('tbody tr').nth(1)).toHaveText(
    /status\s*none\s*Attribute\s*Text\s*not read/,
  )
  await views.getByRole('link', { name: 'History' }).click()
  await expect(page).toHaveTitle('sales-orders · History · Semantic Layer · AbcDw')
  await expect(entries).toHaveCount(3)
  await expect(entries.nth(1)).toContainText('Changed')
  await expect(entries.nth(1).locator('pre')).toContainText('"field": "status"')
  await expect(entries.nth(1).locator('pre del').first()).toBeVisible()
  await expect(entries.nth(1).getByLabel('Compare with revision 1')).toBeChecked()

  // The dataset is taken away in the same form: the population stays, the history stays, and its entities can no longer be read.
  await views.getByRole('link', { name: 'Definition' }).click()
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  form = page.getByRole('dialog', { name: 'Change population sales-orders' })
  await form.getByLabel('Dataset', { exact: true }).selectOption('')
  await form.getByLabel('Why').fill('The orders are being rebuilt.')
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByText('It is not read from a dataset yet')).toBeVisible()
  await expect(page.locator('.detail-header')).toContainText('not mapped yet')
  await views.getByRole('link', { name: 'History' }).click()
  await expect(entries).toHaveCount(4)
  await expect(entries.nth(1)).toContainText('Removed')
  await expect(entries.nth(1)).toContainText('The orders are being rebuilt.')
  await views.getByRole('link', { name: 'Entities' }).click()
  await expect(page.getByRole('heading', { name: 'There is no dataset to read from' })).toBeVisible()

  // It is read from its dataset again, as it was.
  const again = await request.put('/api/semantic/populations/sales-orders/mapping', {
    data: {
      definition: {
        population: 'sales-orders',
        core: {
          dataset: { schema: 'source_shop', name: 'sales_orders' },
          fields: [
            { field: 'order-number', column: { name: 'order_id' } },
            { field: 'status', column: { name: 'status' } },
            { field: 'amount', column: { name: 'amount' } },
            { field: 'customer', column: { name: 'customer_id' } },
          ],
        },
      },
    },
  })
  expect(again.status(), await again.text()).toBe(200)
  const fieldValues = page.getByRole('group', { name: 'Population fields' })

  // Once the entities of the population have a name together, they are counted by it.
  await define(request, '/populations/sales-orders', {
    singularId: 'sales-order',
    pluralId: 'sales-orders',
    singularName: 'Sales Order',
    pluralName: 'Orders',
    entityAttributeFields: [
      { id: 'order-number', kind: 'text' },
      { id: 'status', kind: 'text' },
      { id: 'amount', kind: 'number' },
      { id: 'tags', kind: 'text', forms: ['list'] },
    ],
    entityRelationFields: [{ id: 'customer', target: 'customer' }],
    keyFields: ['order-number'],
    populationAttributeFields: [
      { id: 'how-many', name: 'Number of orders', kind: 'integer', expression: 'members().count()' },
      { id: 'worth', kind: 'number', expression: 'members().sum(amount)' },
    ],
  })
  await page.goto('/semantic-layer/populations/sales-orders')
  await expect(page.getByRole('heading', { name: 'Orders', exact: true })).toBeVisible()
  await expect(page.getByText('1–3 of 3 Orders')).toBeVisible()

  // What the population says of all of them stands over them with its values: the two levels of one definition.
  // Both follow the filters that are set.
  await expect(fieldValues.getByText('Of all Orders')).toBeVisible()
  await expect(fieldValues.locator('figure')).toHaveText([/Number of orders\s*3/, /worth\s*400\.5/])
  await filter.getByLabel('Column to filter on').selectOption('status')
  await filter.getByLabel('How to compare').selectOption({ label: 'is' })
  await filter.getByLabel('Value to compare with').fill('open')
  await filter.getByRole('button', { name: 'Filter' }).click()
  await expect(page.getByText('1–2 of 2 Orders')).toBeVisible()
  await expect(fieldValues.getByText('Of those that meet the filters')).toBeVisible()
  await expect(fieldValues.locator('figure')).toHaveText([/Number of orders\s*2/, /worth\s*350/])

  // The fields are shown in the order the population names for them, which its form sets: a field is moved up and
  // down there, across the types. What it says of all of them is ordered the same way.
  await page.goto('/semantic-layer/populations/sales-orders?tab=definition')
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  form = page.getByRole('dialog', { name: 'Change population sales-orders' })
  await expect(form.getByLabel('ID of entity field 5')).toHaveValue('customer')
  for (const place of [5, 4, 3]) {
    await form.getByRole('button', { name: `Move entity field ${place} up` }).click()
  }
  await expect(form.getByLabel('ID of entity field 2')).toHaveValue('customer')
  await expect(form.getByLabel('Type of entity field 2')).toHaveValue('relation')
  await expect(form.getByLabel('Column of entity field 2')).toHaveValue('customer_id')
  await expect(form.getByLabel('ID of population field 1')).toHaveValue('how-many')
  await form.getByRole('button', { name: 'Move population field 1 down' }).click()
  await expect(form.getByLabel('ID of population field 1')).toHaveValue('worth')
  await form.getByLabel('Why').fill('The customer beside the number.')
  await form.getByRole('button', { name: 'Save changes' }).click()
  const firstCells = (name: string) => page.getByRole('table', { name }).locator('tbody tr td:first-child')
  await expect(firstCells('Entity fields')).toHaveText([/order-number/, /customer/, /status/, /amount/, /tags/])
  await expect(firstCells('Population fields')).toHaveText([/worth/, /how-many/])
  const ordered = (await (await request.get('/api/semantic?expressions=text')).json()).populations.find(
    (each: { pluralId: string }) => each.pluralId === 'sales-orders',
  )
  expect(ordered.entityFieldOrder).toEqual(['order-number', 'customer', 'status', 'amount', 'tags'])
  // Fields of one type keep their order in the list of that type, which needs no order beside it.
  expect(ordered.populationAttributeFields.map((each: { id: string }) => each.id)).toEqual(['worth', 'how-many'])
  expect(ordered.populationFieldOrder).toBeUndefined()
  expect(ordered.entityAttributeFields.map((each: { id: string }) => each.id)).toEqual(['order-number', 'status', 'amount', 'tags'])

  // The columns of its entities follow that order, and so do the values over them.
  await views.getByRole('link', { name: 'Entities' }).click()
  await expect(page.getByRole('table', { name: 'The Orders' }).locator('thead th')).toHaveText([
    /order-number\s*key/,
    /customer\s*name/,
    'status',
    'amount',
  ])
  await expect(fieldValues.locator('figure')).toHaveText([/worth\s*400\.5/, /Number of orders\s*3/])

  // A population field that tells them apart is added in the small form by what it says and the field it is of,
  // and the form writes the formula: here the quarter an order falls in by its amount. It ranks each order among
  // the others, and a query tells the orders apart by it.
  await views.getByRole('link', { name: 'Definition' }).click()
  await page.getByRole('button', { name: 'Add a population field' }).click()
  const added = page.getByRole('dialog', { name: 'New population field of Orders' })
  await added.getByLabel('ID', { exact: true }).fill('amount-quartile')
  await expect(added.getByLabel('Field', { exact: true })).toHaveCount(0)
  await added.getByLabel('What it says').selectOption({ label: 'Quartile of a field' })
  await expect(added.getByLabel('Field', { exact: true })).toHaveValue('amount')
  await expect(added.getByText(/Its formula is\s*quartile\(amount\)/)).toBeVisible()
  await expect(added.getByRole('option', { name: 'Year of a date' })).toBeDisabled()
  await added.getByRole('button', { name: 'Add field' }).click()
  await expect(firstCells('Population fields')).toHaveText([/worth/, /how-many/, /amount-quartile/])
  await expect(page.getByRole('table', { name: 'Population fields' }).locator('tbody tr').last()).toHaveText(
    /amount-quartile\s*none\s*Segment\s*Integer\s*formula\s*quartile\(amount\)/,
  )
  const quarters = await request.post('/api/semantic/queries/pages', {
    data: {
      query: {
        root: {
          id: 'quarters',
          kind: 'aggregate',
          source: { population: 'sales-orders' },
          segments: [{ id: 'quarter', segment: 'amount-quartile' }],
          attributes: [
            { id: 'orders', attribute: 'how-many' },
            { id: 'worth', attribute: 'worth' },
          ],
        },
      },
    },
  })
  expect(quarters.status(), await quarters.text()).toBe(200)
  // Three orders: the smallest is the first quarter, and so on. A page writes a number as it is, digit for digit.
  const rows = (await quarters.json()).rows as { values: Record<string, string> }[]
  expect(rows.map((row) => [row.values.quarter, row.values.orders, row.values.worth])).toEqual([
    ['1', '1', '50.5'],
    ['2', '1', '100'],
    ['3', '1', '250'],
  ])

  // On the Entities view a segment stands among what is said of all of them as the choice of one of its values,
  // and works as a filter: with a value chosen, the orders shown are those that have it, and the values over them
  // are worked out over those.
  await views.getByRole('link', { name: 'Entities' }).click()
  const orders = page.getByRole('table', { name: 'The Orders' })
  const quarter = fieldValues.getByLabel('amount-quartile')
  await expect(quarter.locator('option')).toHaveText(['All', '1', '2', '3'])
  await expect(orders.locator('tbody tr')).toHaveCount(3)
  await quarter.selectOption({ label: '2' })
  await expect(fieldValues.getByText('Of those with amount-quartile 2')).toBeVisible()
  await expect(orders.locator('tbody tr')).toHaveText([/A-1\s*Zenith\s*open\s*100/])
  await expect(fieldValues.locator('figure')).toHaveText([/worth\s*100/, /Number of orders\s*1/])
  await expect(page.getByText('1–1 of 1 Orders')).toBeVisible()

  // An order is ranked among all the orders, whatever is filtered: with only the open ones shown, the second
  // quarter is still the order of 100, and the first holds none of them, since its order is shipped.
  await filter.getByLabel('Column to filter on').selectOption('status')
  await filter.getByLabel('How to compare').selectOption({ label: 'is' })
  await filter.getByLabel('Value to compare with').fill('open')
  await filter.getByRole('button', { name: 'Filter' }).click()
  await expect(fieldValues.getByText('Of those with amount-quartile 2, that meet the filters')).toBeVisible()
  await expect(orders.locator('tbody tr')).toHaveText([/A-1\s*Zenith\s*open\s*100/])
  await expect(quarter.locator('option')).toHaveText(['All', '1', '2', '3'])
  await quarter.selectOption({ label: '1' })
  await expect(page.getByRole('heading', { name: 'None meets the filters' })).toBeVisible()
  await page.getByRole('button', { name: 'Clear the filters' }).click()
  await expect(orders.locator('tbody tr')).toHaveText([/A-2\s*Zenith\s*shipped\s*50\.5/])
  await fieldValues.getByRole('button', { name: 'Show all' }).click()
  await expect(orders.locator('tbody tr')).toHaveCount(3)
  await expect(fieldValues.getByText('Of all Orders')).toBeVisible()

  // A second segment, told apart by a field as it stands. Values of two segments are chosen together, and where no
  // order has both, that is said: the shipped order is of the first quarter, not the third.
  await views.getByRole('link', { name: 'Definition' }).click()
  await page.getByRole('button', { name: 'Add a population field' }).click()
  await added.getByLabel('ID', { exact: true }).fill('by-status')
  await added.getByLabel('What it says').selectOption({ label: 'A field' })
  await added.getByLabel('Field', { exact: true }).selectOption('status')
  await expect(added.getByText(/Its formula is\s*status\./)).toBeVisible()
  await added.getByRole('button', { name: 'Add field' }).click()
  await expect(firstCells('Population fields')).toHaveText([/worth/, /how-many/, /amount-quartile/, /by-status/])
  await views.getByRole('link', { name: 'Entities' }).click()
  const status = fieldValues.getByLabel('by-status')
  await expect(status.locator('option')).toHaveText(['All', 'open', 'shipped'])
  await status.selectOption({ label: 'shipped' })
  await expect(orders.locator('tbody tr')).toHaveText([/A-2\s*Zenith\s*shipped\s*50\.5/])
  await expect(fieldValues.locator('figure')).toHaveText([/worth\s*50\.5/, /Number of orders\s*1/])
  await quarter.selectOption({ label: '3' })
  await expect(fieldValues.getByText('Of those with amount-quartile 3, by-status shipped')).toBeVisible()
  await expect(page.getByRole('heading', { name: 'None has those values together' })).toBeVisible()
  await expect(fieldValues.locator('figure')).toHaveText([/worth\s*none/, /Number of orders\s*none/])
  await page.getByRole('main').getByRole('button', { name: 'Show all' }).last().click()
  await expect(orders.locator('tbody tr')).toHaveCount(3)
  await expect(quarter).toHaveValue('')
  await expect(status).toHaveValue('')
})
