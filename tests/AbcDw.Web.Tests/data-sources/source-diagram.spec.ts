import type { APIRequestContext } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// The diagram of a source, on its Diagram tab between Datasets and History: its datasets as the
// tables of an entity-relationship diagram, with their columns and keys, the foreign keys
// between them as lines, and the tables they refer to that are not registered in grey.

/** Customers, the orders that refer to them, and each order's lines, which refer to the orders and to the products. */
const shop = `
  CREATE SCHEMA shop;
  CREATE TABLE shop.customers (customer_id integer PRIMARY KEY, name text NOT NULL);
  CREATE TABLE shop.products (product_id integer PRIMARY KEY, label text);
  CREATE TABLE shop.orders (
    order_id integer PRIMARY KEY,
    customer_id integer NOT NULL REFERENCES shop.customers,
    referred_by integer REFERENCES shop.orders,
    placed_on date);
  CREATE TABLE shop.order_lines (
    order_id integer REFERENCES shop.orders,
    line integer,
    product_id integer REFERENCES shop.products,
    PRIMARY KEY (order_id, line));
`

async function register(request: APIRequestContext, id: string, columns: string[]) {
  const answer = await request.post('/api/data-sources/shop/datasets', {
    data: { id, backingRelation: { schema: 'shop', name: id }, columns },
  })
  expect(answer.status(), await answer.text()).toBe(201)
}

test('the datasets of a source are drawn as tables with their keys, joined by their foreign keys', async ({
  app,
  page,
  request,
}) => {
  sql(readEnvironment(), shop, app.database)
  expect((await request.post('/api/data-sources', { data: { id: 'shop' } })).status()).toBe(201)
  await register(request, 'customers', ['customer_id', 'name'])
  await register(request, 'orders', ['order_id', 'customer_id', 'referred_by', 'placed_on'])
  await register(request, 'order_lines', ['order_id', 'line', 'product_id'])

  await page.goto('/data-sources/sources/shop')
  const views = page.getByRole('navigation', { name: 'Views of the source' })
  await expect(views.getByRole('link')).toHaveText(['Datasets', 'Diagram', 'Dependencies', 'History'])
  await views.getByRole('link', { name: 'Diagram' }).click()
  await expect(page).toHaveURL(/\/data-sources\/sources\/shop\?tab=diagram$/)
  await expect(page).toHaveTitle('shop · Diagram · Data Sources · AbcDw')

  const drawing = page.getByRole('group', { name: 'The datasets of shop and the foreign keys between them' })
  const box = (title: string) => drawing.locator('.er-box', { has: page.locator('.er-title', { hasText: title }) })

  // Each dataset, with its columns in order, the key's marked, and the foreign keys' too.
  await expect(drawing.locator('.er-box .er-title')).toHaveCount(4)
  await expect(box('order_lines').locator('.er-column')).toHaveText(['order_id', 'line', 'product_id'])
  await expect(box('order_lines').locator('.er-mark')).toHaveText(['PK FK', 'PK', 'FK'])
  await expect(box('orders').locator('.er-mark')).toHaveText(['PK', 'FK', 'FK', ''])
  await expect(box('orders').locator('.er-type')).toHaveText(['Int32', 'Int32', 'Int32', 'Date'])

  // The products are referred to and not registered: grey, with the columns of their table.
  const products = box('shop.products')
  await expect(products).toHaveClass(/other/)
  await expect(products.locator('.er-tag')).toHaveText('not registered')
  await expect(products.locator('.er-column')).toHaveText(['product_id', 'label'])
  await expect(products.locator('.er-mark')).toHaveText(['PK', ''])

  // A line for each foreign key, the one of orders to themselves among them, and each says what it joins.
  await expect(drawing.locator('.er-line')).toHaveCount(4)
  await expect(drawing.locator('.dependency-line-reach title')).toHaveText(
    [
      'order_lines.order_id refers to orders.order_id (order_lines_order_id_fkey)',
      'order_lines.product_id refers to shop.products.product_id (order_lines_product_id_fkey)',
      'orders.customer_id refers to customers.customer_id (orders_customer_id_fkey)',
      'orders.referred_by refers to orders.order_id (orders_referred_by_fkey)',
    ],
  )

  // The tables a table refers to stand to its left.
  const left = async (title: string) => (await box(title).locator('.er-frame').boundingBox())!.x
  expect(await left('customers')).toBeLessThan(await left('orders'))
  expect(await left('orders')).toBeLessThan(await left('order_lines'))

  // A grey table leads to where it can be looked at and registered, and a dataset to its page.
  await products.click()
  await expect(page).toHaveURL(/\/data-sources\/sources\/shop\/relations\/shop\/products$/)
  await page.goBack()
  await box('customers').click()
  await expect(page).toHaveURL(/\/data-sources\/sources\/shop\/datasets\/customers$/)
})

test('a source without datasets has nothing to draw', async ({ page, request }) => {
  expect((await request.post('/api/data-sources', { data: { id: 'empty' } })).status()).toBe(201)

  await page.goto('/data-sources/sources/empty?tab=diagram')

  await expect(page.getByRole('heading', { name: 'There is nothing to draw yet' })).toBeVisible()
})
