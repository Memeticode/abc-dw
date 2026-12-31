import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// A database keeps the semantic layer as the version of AbcDw that saved it wrote it. One that
// still holds a field that leads to some entities by a filter beside its relation field is not
// read: the page says so in the server's words, with what the field is written as now, and
// once the layer is cleared as the README says, it is entered again.

test('a layer an earlier version kept is told on the page, and is entered again once it is cleared', async ({ app, page, request }) => {
  const put = async (id: string, definition: object) => {
    const answer = await request.put(`/api/semantic/populations/${id}`, { data: { definition } })
    expect(answer.status(), await answer.text()).toBe(200)
  }
  const customers = {
    singularId: 'customer',
    pluralId: 'customers',
    pluralName: 'Customers',
    entityAttributeFields: [{ id: 'id', kind: 'integer' }],
    keyFields: ['id'],
  }
  const orders = {
    singularId: 'order',
    pluralId: 'orders',
    pluralName: 'Orders',
    entityAttributeFields: [
      { id: 'id', kind: 'integer' },
      { id: 'status', kind: 'text' },
    ],
    entityRelationFields: [{ id: 'customer', target: 'customer' }],
    keyFields: ['id'],
  }
  const leading = [{ id: 'orders', target: 'orders', relation: 'customer' }]
  await put('customers', customers)
  await put('orders', orders)
  await put('customers', { ...customers, entityPopulationFields: leading })

  // What an earlier version kept of the customers: their open orders as the other side of the relation field, with
  // a filter. Nothing writes that any more, so it is put where the layer is kept.
  const then = JSON.stringify({
    ...customers,
    entityPopulationFields: [
      ...leading,
      {
        id: 'open-orders',
        target: 'orders',
        relation: 'customer',
        filter: {
          piece: 'function',
          function: 'equals',
          arguments: [
            { piece: 'field', path: ['status'] },
            { piece: 'value', kind: 'text', text: 'open' },
          ],
        },
      },
    ],
  })
  sql(
    readEnvironment(),
    `UPDATE semantic_registry.object SET document = '${then.replaceAll("'", "''")}' WHERE kind = 'population' AND id = 'customers'`,
    app.database,
  )

  // The page shows nothing of the layer, and says why in the server's words: which field, what it is written as
  // now, and where it says what to do with such a layer.
  await page.goto('/semantic-layer')
  const list = page.getByRole('complementary', { name: 'Semantic layer' })
  const told = list.getByRole('alert')
  await expect(told).toContainText('The semantic layer this database keeps holds a definition that is not written as one is now')
  await expect(told).toContainText("Field 'open-orders' of population 'customers' has a filter, which a field that leads to many no longer takes")
  await expect(told).toContainText('give it the expression orders.where(equals(status, "open"))')
  await expect(told).toContainText("The README says, under 'An older development database', how such a layer is cleared.")
  await expect(list.locator('.tree-link')).toHaveCount(0)

  // Cleared as the README says, the layer has nothing in it, and is entered again as a field is written now.
  sql(readEnvironment(), 'DELETE FROM semantic_registry.object_revision; DELETE FROM semantic_registry.object;', app.database)
  await told.getByRole('button', { name: 'Try again' }).click()
  await expect(list.getByText('There are no populations yet.')).toBeVisible()
  await put('customers', customers)
  await put('orders', orders)
  await put('customers', {
    ...customers,
    entityPopulationFields: [...leading, { id: 'open-orders', target: 'orders', expression: 'orders.where(equals(status, "open"))' }],
  })
  await page.reload()
  await expect(list.locator('.tree-link')).toHaveText(['Customers', 'Orders'])
})
