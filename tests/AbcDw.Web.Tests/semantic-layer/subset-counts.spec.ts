import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// Over the entities of a population stands what it says of all of them. A subset stands there
// with how many of the entities shown it holds: all of them, those of the values of segments
// that are chosen, or those that meet the filters, counted by the same request as the attributes.

/** Four orders: two open, one of them late, one shipped, and one whose status is not known. */
const shop = `
  CREATE SCHEMA shop;
  CREATE TABLE shop.sales_orders (order_id text PRIMARY KEY, status text, amount numeric(12, 2), late boolean);
  INSERT INTO shop.sales_orders VALUES
    ('A-1', 'open', 100.00, true), ('A-2', 'shipped', 50.50, false), ('B-3', 'open', 250.00, false), ('B-4', NULL, 10.00, false);
`

test('the entities of a population are shown under a count of each of its subsets', async ({ app, page, request }) => {
  sql(readEnvironment(), shop, app.database)
  expect((await request.post('/api/data-sources', { data: { id: 'shop' } })).status()).toBe(201)
  const registered = await request.post('/api/data-sources/shop/datasets', {
    data: { id: 'sales_orders', backingRelation: { schema: 'shop', name: 'sales_orders' }, columns: ['order_id', 'status', 'amount', 'late'] },
  })
  expect(registered.status(), await registered.text()).toBe(201)
  const defined = await request.put('/api/semantic/populations/orders', {
    data: {
      definition: {
        singularId: 'order',
        pluralId: 'orders',
        singularName: 'Order',
        pluralName: 'Orders',
        entityAttributeFields: [
          { id: 'order-number', kind: 'text' },
          { id: 'status', kind: 'text' },
          { id: 'amount', kind: 'number' },
          { id: 'is-late', kind: 'boolean' },
          { id: 'is-open', kind: 'boolean', expression: 'equals(status, "open")' },
        ],
        keyFields: ['order-number'],
        populationSegmentFields: [{ id: 'by-status', kind: 'text', expression: 'status' }],
        populationSubsetFields: [
          { id: 'open-orders', name: 'Open orders', target: 'orders', expression: 'members().where(is-open)' },
          { id: 'late-open-orders', target: 'orders', expression: 'members().open-orders.where(is-late)' },
        ],
        populationAttributeFields: [
          { id: 'how-many', name: 'Number of orders', kind: 'integer', expression: 'members().count()' },
          { id: 'worth', kind: 'number', expression: 'members().sum(amount)' },
        ],
      },
      mapping: {
        population: 'orders',
        core: {
          dataset: { schema: 'source_shop', name: 'sales_orders' },
          fields: [
            { field: 'order-number', column: { name: 'order_id' } },
            { field: 'status', column: { name: 'status' } },
            { field: 'amount', column: { name: 'amount' } },
            { field: 'is-late', column: { name: 'late' } },
          ],
        },
      },
    },
  })
  expect(defined.status(), await defined.text()).toBe(200)

  // What is asked beside the list of the entities: one request for what the population says of all of them, in
  // which the subsets are counted with the attributes.
  const asked: { subsets?: unknown; attributes?: unknown }[] = []
  page.on('request', (sent) => {
    const body = sent.method() === 'POST' && sent.url().endsWith('/api/semantic/queries/pages') ? sent.postDataJSON() : null
    const said = body?.query?.root?.id === 'said' ? body.query.root : body?.query?.root?.children?.[0]?.node
    if (said?.id === 'said') asked.push(said)
  })

  await page.goto('/semantic-layer/populations/orders')
  await expect(page.getByText('1–4 of 4 Orders')).toBeVisible()
  const fieldValues = page.getByRole('group', { name: 'Population fields' })

  // Of all orders: two are open, the one whose status is not known is not, and one of the open ones is late. Each
  // subset stands in its place among the fields, with its count.
  await expect(fieldValues.getByText('Of all Orders')).toBeVisible()
  await expect(fieldValues.locator('figure')).toHaveText([/Open orders\s*2/, /late-open-orders\s*1/, /Number of orders\s*4/, /worth\s*410\.5/])
  expect(asked).toHaveLength(1)
  expect(asked[0].subsets).toEqual([
    { id: 'open-orders', subset: 'open-orders' },
    { id: 'late-open-orders', subset: 'late-open-orders' },
  ])
  expect(asked[0].attributes).toEqual([
    { id: 'how-many', attribute: 'how-many' },
    { id: 'worth', attribute: 'worth' },
  ])

  // With a value of a segment chosen, the counts are of the orders that have it: none of the shipped ones is open.
  const status = fieldValues.getByLabel('by-status')
  await status.selectOption({ label: 'shipped' })
  await expect(page.getByText('1–1 of 1 Orders')).toBeVisible()
  await expect(fieldValues.locator('figure')).toHaveText([/Open orders\s*0/, /late-open-orders\s*0/, /Number of orders\s*1/, /worth\s*50\.5/])
  await status.selectOption({ label: 'All' })

  // With a filter set, they are of the orders that meet it: of the two that come to more than 60 both are open.
  const filter = page.getByRole('form', { name: 'Add a filter' })
  await filter.getByLabel('Column to filter on').selectOption('amount')
  await filter.getByLabel('How to compare').selectOption({ label: 'is greater than' })
  await filter.getByLabel('Value to compare with').fill('60')
  await filter.getByRole('button', { name: 'Filter' }).click()
  await expect(page.getByText('1–2 of 2 Orders')).toBeVisible()
  await expect(fieldValues.locator('figure')).toHaveText([/Open orders\s*2/, /late-open-orders\s*1/, /Number of orders\s*2/, /worth\s*350/])
})
