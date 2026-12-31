import { readFileSync } from 'node:fs'
import path from 'node:path'
import type { APIRequestContext, Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, repoRoot, sql } from '../support/environment.ts'

// What an entity has of the members it leads to, as a field of the entity: how many orders a
// customer has, and what they come to. The customers and the orders are those the core's
// tests keep with the rows a query is to give over them, so the pages are held to the same
// rows as the core, each engine, and the API. The populations go by the IDs the core's tests
// give them, `customers` and `orders`, which the query they keep asks by.

/** A file the core's tests keep beside their queries. */
const kept = (name: string) =>
  JSON.parse(readFileSync(path.join(repoRoot, 'tests', 'AbcDw.Core.Tests', 'Semantic', 'Query', 'Fixtures', name), 'utf8'))

interface Kept {
  customers: { id: number; name: string }[]
  orders: { id: number; status: string; amount: number; customer: number | null }[]
  rows: { name: string; orders: number; spend: number | null }[]
}

/** The customers and the orders of the fixture as two tables the consumer may read, whose columns are named nothing like the fields. */
function tables({ customers, orders }: Kept) {
  return `
    CREATE TABLE reference.account (account_no int NOT NULL PRIMARY KEY, title varchar(40));
    CREATE TABLE reference.sale (sale_key int NOT NULL PRIMARY KEY, state varchar(10), net decimal(12, 2), account_ref int);
    GRANT SELECT ON reference.account, reference.sale TO abcdw_consumer;
    INSERT INTO reference.account VALUES ${customers.map((each) => `(${each.id}, '${each.name}')`).join(', ')};
    INSERT INTO reference.sale VALUES ${orders
      .map((each) => `(${each.id}, '${each.status}', ${each.amount}, ${each.customer ?? 'NULL'})`)
      .join(', ')};
  `
}

async function put(request: APIRequestContext, address: string, data: unknown) {
  const answer = await request.put(`/api/semantic${address}`, { data })
  expect(answer.status(), await answer.text()).toBe(200)
}

const mapped = (population: string, table: string, fields: [string, string][]) => ({
  population,
  core: { dataset: { schema: 'reference', name: table }, fields: fields.map(([field, column]) => ({ field, column: { name: column } })) },
})

/**
 * Puts the customers and the orders in the database, and defines and maps them. A customer's
 * purchases and its spend are what all its orders say of their count and of their amounts,
 * each worked out by a formula that is the way there. A third field is worked out by a
 * calculation of the second, twice what a customer spent. All customers are told apart by the
 * quarter their spend falls in and say what they spent together, which adds up what each
 * has of its own orders, and the buyers are those that spent more than ten.
 */
async function define(request: APIRequestContext, database: string) {
  sql(readEnvironment(), tables(kept('customer-orders.rows.json')), database)
  const plain = [
    { id: 'id', kind: 'integer' },
    { id: 'name', kind: 'text' },
  ]
  // A customer leads to its orders and an order back to its customer, so the customers come first without what each has of its orders.
  await put(request, '/populations/customers', {
    definition: { singularId: 'customer', pluralId: 'customers', singularName: 'Customer', entityAttributeFields: plain, keyFields: ['id'] },
    mapping: mapped('customers', 'account', [
      ['id', 'account_no'],
      ['name', 'title'],
    ]),
  })
  // An order leads to one customer, which it names by the singular ID.
  await put(request, '/populations/orders', {
    definition: {
      singularId: 'order',
      pluralId: 'orders',
      singularName: 'Order',
      pluralName: 'Orders',
      entityAttributeFields: [
        { id: 'id', kind: 'integer' },
        { id: 'status', kind: 'text' },
        { id: 'amount', kind: 'number' },
      ],
      entityRelationFields: [{ id: 'customer', target: 'customer' }],
      keyFields: ['id'],
      populationAttributeFields: [
        { id: 'order-count', kind: 'integer', expression: 'members().count()' },
        { id: 'total-amount', kind: 'number', expression: 'members().sum(amount)' },
      ],
    },
    mapping: mapped('orders', 'sale', [
      ['id', 'sale_key'],
      ['status', 'state'],
      ['amount', 'net'],
      ['customer', 'account_ref'],
    ]),
  })
  // A customer leads to many orders, which it names by the plural ID.
  await put(request, '/populations/customers', {
    definition: {
      singularId: 'customer',
      pluralId: 'customers',
      singularName: 'Customer',
      pluralName: 'Customers',
      entityAttributeFields: [
        ...plain,
        { id: 'purchases', kind: 'integer', expression: 'orders.order-count' },
        { id: 'spend', kind: 'number', expression: 'orders.total-amount' },
        { id: 'twice', kind: 'number', expression: 'add(spend, spend)' },
      ],
      entityPopulationFields: [
        { id: 'orders', target: 'orders', relation: 'customer' },
        { id: 'open-orders', target: 'orders', expression: 'orders.where(equals(status, "open"))' },
      ],
      keyFields: ['id'],
      populationSegmentFields: [{ id: 'spend-band', kind: 'integer', expression: 'quartile(spend)' }],
      populationAttributeFields: [
        { id: 'customer-count', kind: 'integer', expression: 'members().count()' },
        { id: 'total-spend', kind: 'number', expression: 'members().sum(spend)' },
      ],
    },
  })
}

/** What the cells of each row of a table of members say. */
async function expectRows(page: Page, table: string, expected: string[][]) {
  const rows = page.getByRole('table', { name: table }).locator('tbody tr')
  await expect(rows).toHaveCount(expected.length)
  for (const [at, cells] of expected.entries()) {
    await expect(rows.nth(at).locator('td')).toHaveText(cells)
  }
}

test('what a customer has of its orders is a field of the customer: shown, ordered by, filtered by, and ranked by', async ({
  app,
  page,
  request,
}) => {
  test.slow()
  await define(request, app.database)
  // Every time the list of the members is asked for, and everything else that is asked of the data, with how it was answered.
  const listed: number[] = []
  const answered: number[] = []
  page.on('response', (response) => {
    if (response.url().endsWith('/api/semantic/members/pages')) listed.push(response.status())
    if (response.url().endsWith('/api/semantic/queries/pages')) answered.push(response.status())
  })

  // The fields a formula works out as the way to what its orders say stand among the others, each marked as
  // worked out. The rows are those the core's tests keep: no order is 0, and what no order comes to is nothing.
  await page.goto('/semantic-layer/populations/customers')
  const customers = page.getByRole('table', { name: 'The Customers' })
  await expect(customers.locator('thead th')).toHaveText([
    /^id\s*key$/,
    'name',
    /^purchases\s*formula$/,
    /^spend\s*formula$/,
    /^twice\s*formula$/,
  ])
  await expect(customers.locator('thead th').nth(3).getByText('formula')).toHaveAttribute('title', 'Worked out as orders.total-amount')
  await expect(customers.locator('thead th').nth(4).getByText('formula')).toHaveAttribute('title', 'Worked out as add(spend, spend)')
  const fixture: Kept = kept('customer-orders.rows.json')
  await expectRows(
    page,
    'The Customers',
    fixture.rows.map((row, at) => [
      String(fixture.customers[at].id),
      row.name,
      String(row.orders),
      row.spend === null ? 'null' : String(row.spend),
      row.spend === null ? 'null' : String(row.spend * 2),
    ]),
  )

  // A field that a calculation works out stands among the others and is read as they are: twice what each spent,
  // and nothing for the customer who spent nothing. Nothing is left out. The list was asked for once, and was answered.
  await expectRows(page, 'The Customers', [
    ['1', 'Ada', '3', '50', '100'],
    ['2', 'Grace', '1', '5', '10'],
    ['3', 'Edsger', '0', 'null', 'null'],
  ])
  await expect(page.getByText('1–3 of 3 Customers')).toBeVisible()
  await expect(page.getByText(/is not shown\./)).toHaveCount(0)
  expect(listed).toEqual([200])

  // The rows are put in the order of what a customer spent when its heading is chosen: the smallest first, then
  // the largest first, and the customer with nothing last either way.
  const names = customers.locator('tbody tr td:nth-child(2)')
  const spend = customers.getByRole('button', { name: /^spend/ })
  await spend.click()
  await expect(names).toHaveText(['Grace', 'Ada', 'Edsger'])
  await spend.click()
  await expect(names).toHaveText(['Ada', 'Grace', 'Edsger'])
  await spend.click()
  await expect(names).toHaveText(['Ada', 'Grace', 'Edsger'])
  await expect(customers.locator('thead th').nth(3)).not.toHaveAttribute('aria-sort')

  // They are narrowed by it as by any field, and what is said of all customers follows: one spent more than ten,
  // with all three of her orders still hers, and one made no purchase.
  const fieldValues = page.getByRole('group', { name: 'Population fields' })
  const filter = page.getByRole('form', { name: 'Add a filter' })
  await expect(fieldValues.locator('figure')).toHaveText([/customer-count\s*3/, /total-spend\s*55/])
  await expect(filter.getByLabel('Column to filter on').locator('option')).toHaveText(['id', 'name', 'purchases', 'spend', 'twice'])
  await filter.getByLabel('Column to filter on').selectOption('spend')
  await filter.getByLabel('How to compare').selectOption({ label: 'is greater than' })
  await filter.getByLabel('Value to compare with').fill('10')
  await filter.getByRole('button', { name: 'Filter' }).click()
  await expectRows(page, 'The Customers', [['1', 'Ada', '3', '50', '100']])
  await expect(page.getByText('1–1 of 1 Customers')).toBeVisible()
  await expect(fieldValues.locator('figure')).toHaveText([/customer-count\s*1/, /total-spend\s*50/])
  await page.getByRole('button', { name: 'Remove the filter on spend' }).click()
  await filter.getByLabel('Column to filter on').selectOption('purchases')
  await filter.getByLabel('How to compare').selectOption({ label: 'is' })
  await filter.getByLabel('Value to compare with').fill('0')
  await filter.getByRole('button', { name: 'Filter' }).click()
  await expectRows(page, 'The Customers', [['3', 'Edsger', '0', 'null', 'null']])
  await page.getByRole('button', { name: 'Remove the filter on purchases' }).click()
  await expect(page.getByText('1–3 of 3 Customers')).toBeVisible()

  // What a calculation works out narrows and orders the customers as a field read from a column does: the one whose
  // spend doubled is under fifty, and then all of them, the largest first.
  await filter.getByLabel('Column to filter on').selectOption('twice')
  await filter.getByLabel('How to compare').selectOption({ label: 'is less than' })
  await filter.getByLabel('Value to compare with').fill('50')
  await filter.getByRole('button', { name: 'Filter' }).click()
  await expectRows(page, 'The Customers', [['2', 'Grace', '1', '5', '10']])
  await page.getByRole('button', { name: 'Remove the filter on twice' }).click()
  const twice = customers.getByRole('button', { name: /^twice/ })
  await twice.click()
  await twice.click()
  await expect(names).toHaveText(['Ada', 'Grace', 'Edsger'])
  await twice.click()
  await expect(page.getByText('1–3 of 3 Customers')).toBeVisible()

  // The customers are told apart by the quarter their spend falls in. Two of them spent something, so they are one
  // to a quarter from the first on, and the customer with no order has no rank: it is with those that have none.
  const band = fieldValues.getByLabel('spend-band')
  await expect(band.locator('option')).toHaveText(['All', '1', '2', '(none)'])
  await band.selectOption({ label: '2' })
  await expectRows(page, 'The Customers', [['1', 'Ada', '3', '50', '100']])
  await band.selectOption({ label: '(none)' })
  await expectRows(page, 'The Customers', [['3', 'Edsger', '0', 'null', 'null']])
  await expect(fieldValues.locator('figure')).toHaveText([/customer-count\s*1/, /total-spend\s*none/])
  await fieldValues.getByRole('button', { name: 'Show all' }).click()
  await expect(page.getByText('1–3 of 3 Customers')).toBeVisible()

  // Nothing that was asked of the data was refused: the list, the values over it, and the values to choose among.
  expect([...listed, ...answered].filter((status) => status !== 200)).toEqual([])

  // The definition says which of its orders each field leads to: all of them, or those its filter lets in.
  await page.goto('/semantic-layer/populations/customers?tab=definition')
  const fields = page.getByRole('table', { name: 'Entity fields' }).locator('tbody tr')
  await expect(fields.nth(5)).toHaveText(/^\s*orders\s*none\s*Population\s*Orders\s*linked to/)
  await expect(fields.nth(6)).toHaveText(/^\s*open-orders\s*none\s*Population\s*Orders\s*formula\s*orders\.where\(equals\(status, "open"\)\)/)

  // With the orders read from nowhere, what a customer has of them is not read, and is not shown as none: the
  // customers are listed with the fields their own dataset holds, and each field that is left out says why, the
  // one that calculates with what the orders come to among them.
  expect((await request.delete('/api/semantic/populations/orders/mapping')).status()).toBe(204)
  await page.goto('/semantic-layer/populations/customers')
  await expect(customers.locator('thead th')).toHaveText([/^id\s*key$/, 'name'])
  await expectRows(page, 'The Customers', [
    ['1', 'Ada'],
    ['2', 'Grace'],
    ['3', 'Edsger'],
  ])
  for (const field of ['purchases', 'spend', 'twice']) {
    await expect(page.getByText(new RegExp(`^${field} is not shown\\. Population 'orders' has no mapping, so its entities cannot be read\\.`))).toBeVisible()
  }
})

test('a report over what customers have of their orders shows no order as 0 and what none comes to as nothing', async ({
  app,
  page,
  request,
}) => {
  await define(request, app.database)

  // The query the core's tests keep, as the one table of a report that is written and looked at before it is saved.
  const report = {
    schemaVersion: 1,
    id: 'customer-orders',
    title: 'Customers and their orders',
    queries: [{ id: 'customers', query: kept('customer-orders.query.json') }],
    root: {
      id: 'customers',
      kind: 'table',
      title: 'Customers',
      query: 'customers',
      levels: [
        {
          node: 'customers',
          columns: [
            { output: 'name', label: 'Customer' },
            { output: 'orders', label: 'Orders', format: 'integer' },
            { output: 'spend', label: 'Spend' },
            { output: 'open-orders', label: 'Open orders', format: 'integer' },
            { output: 'open-amount', label: 'Open amount' },
          ],
        },
      ],
    },
  }
  await page.goto('/reports')
  await page.getByRole('complementary', { name: 'Reports' }).getByRole('button', { name: 'New', exact: true }).click()
  await page.getByLabel('Definition').fill(JSON.stringify(report, null, 2))
  await page.getByRole('button', { name: 'Preview' }).click()
  const rows = page.locator('.report-editor .report').getByRole('table', { name: 'Customers', exact: true }).locator(':scope > tbody > tr')
  await expect(rows).toHaveCount(3)
  for (const [at, cells] of [
    ['Ada', '3', '50', '2', '30'],
    ['Grace', '1', '5', '1', '5'],
    ['Edsger', '0', '—', '0', '—'],
  ].entries()) {
    await expect(rows.nth(at).locator('td')).toHaveText(cells)
  }

  // Looking at it saved nothing.
  expect(await (await request.get('/api/reports')).json()).toEqual([])
})
