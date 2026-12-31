import { expect, test } from '../support/app.ts'

// A field that leads to many entities has one source: the relation field that leads back, or a
// formula that takes all or some of what another such field leads to. The form of a population
// offers the formula beside the relation fields, and keeps what a field says through a change
// to something else. The graph names such a field on the line of the relation it comes from.

test('a field leads to many by a formula in place of a relation field, and keeps it when the population is changed', async ({
  page,
  request,
}) => {
  const put = async (pluralId: string, definition: object) => {
    const saved = await request.put(`/api/semantic/populations/${pluralId}`, { data: { definition } })
    expect(saved.status(), await saved.text()).toBe(200)
  }
  await put('customers', {
    singularId: 'customer',
    pluralId: 'customers',
    pluralName: 'Customers',
    entityAttributeFields: [{ id: 'id', kind: 'integer' }],
    keyFields: ['id'],
  })
  await put('orders', {
    singularId: 'order',
    pluralId: 'orders',
    pluralName: 'Orders',
    entityAttributeFields: [
      { id: 'id', kind: 'integer' },
      { id: 'status', kind: 'text' },
      { id: 'amount', kind: 'number' },
      { id: 'is-open', kind: 'boolean', expression: 'equals(status, "open")' },
    ],
    entityRelationFields: [{ id: 'customer', target: 'customer' }],
    keyFields: ['id'],
    populationSubsetFields: [{ id: 'open-orders', target: 'orders', expression: 'members().where(is-open)' }],
    populationAttributeFields: [{ id: 'total-amount', kind: 'number', expression: 'members().sum(amount)' }],
  })
  await put('customers', {
    singularId: 'customer',
    pluralId: 'customers',
    pluralName: 'Customers',
    entityAttributeFields: [{ id: 'id', kind: 'integer' }],
    entityPopulationFields: [{ id: 'orders', target: 'orders', relation: 'customer' }],
    keyFields: ['id'],
  })
  const kept = async () =>
    (await (await request.get('/api/semantic?expressions=text')).json()).populations.find(
      (each: { pluralId: string }) => each.pluralId === 'customers',
    )

  // In the form, a population field is led back by a relation field, or is worked out by a formula: the choice of
  // the relation field offers the formula, and the row then asks for it. A field has no filter either way.
  await page.goto('/semantic-layer/populations/customers?tab=definition')
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  const form = page.getByRole('dialog', { name: 'Change population customers' })
  await expect(form.getByLabel('Relation field that leads back to entity field 2')).toHaveValue('customer')
  await expect(form.getByLabel('Filter of entity field 2')).toHaveCount(0)
  await form.getByRole('button', { name: 'Add field' }).click()
  await form.getByLabel('ID of entity field 3').fill('open-orders')
  await form.getByLabel('Type of entity field 3').selectOption({ label: 'Population' })
  await form.getByLabel('Population that entity field 3 leads to many of').selectOption({ label: 'Orders' })
  await expect(form.getByLabel('Formula of entity field 3')).toHaveCount(0)
  await form.getByLabel('Relation field that leads back to entity field 3').selectOption({ label: 'A formula' })

  // What the formula gives has to be many of the orders: a number of them is refused in the server's words.
  await form.getByLabel('Formula of entity field 3').fill('orders.count()')
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(form.getByRole('alert')).toContainText(
    "Field 'open-orders' of entity 'customer' leads to many entities of population 'orders' for each one, and its expression " +
      'gives Integer for each member.',
  )
  await form.getByLabel('Formula of entity field 3').fill('orders.open-orders')
  await form.getByRole('button', { name: 'Save changes' }).click()

  // The page says where each field leads from: a relation field that leads back, or the formula.
  const entityFields = page.getByRole('table', { name: 'Entity fields' })
  await expect(entityFields.locator('tbody tr')).toHaveText([
    /id\s*none\s*Attribute\s*Integer/,
    /orders\s*none\s*Population\s*Orders[\s\S]*each led back by its\s*customer/,
    /open-orders\s*none\s*Population\s*Orders\s*formula\s*orders\.open-orders/,
  ])
  expect((await kept()).entityPopulationFields).toEqual([
    { id: 'orders', target: 'orders', relation: 'customer' },
    { id: 'open-orders', target: 'orders', expression: 'orders.open-orders' },
  ])

  // In the graph the line of the relation names the fields of the other side that lead back to the many: the one
  // that is its other side, and after it the one a formula works out from that. Pointing at the line, or at the
  // field in its box, says how it is worked out. A subset stands among what is said of all of them.
  await page.goto('/semantic-layer')
  const drawing = page.getByRole('group', { name: 'The populations of the semantic layer, and the relations between them' })
  await expect(drawing.locator('.line-label')).toHaveText(['customer (orders, open-orders)'])
  await expect(drawing.locator('.dependency-line-reach')).toHaveText([
    /^order\.customer leads to one of customer, and customer\.orders leads back to the many, and customer\.open-orders leads to those of the many that orders\.open-orders gives/,
  ])
  await page.getByRole('button', { name: 'Show the fields', exact: true }).click()
  const box = (title: string) => drawing.locator('.er-box', { has: page.locator('.er-title', { hasText: title }) })
  await expect(box('Customers').locator('.er-row')).toHaveText([
    /^id: Integer, part of the key/,
    /^orders leads to many: Orders/,
    /^open-orders leads to many: Orders, worked out as orders\.open-orders/,
  ])
  await expect(box('Orders').locator('.er-row').filter({ hasText: 'open-orders' })).toHaveText([
    /^open-orders: some of them, worked out as members\(\)\.where\(is-open\)open-ordersSome$/,
  ])
  await page.goto('/semantic-layer/populations/customers?tab=definition')

  // Changed for something else, the population keeps the formula as it is, and the form shows it again.
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  await expect(form.getByLabel('Relation field that leads back to entity field 3')).toHaveValue('=')
  await expect(form.getByLabel('Formula of entity field 3')).toHaveValue('orders.open-orders')
  await form.getByLabel(/^Plural name\s*Optional$/).fill('All customers')
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByRole('heading', { name: 'All customers', exact: true })).toBeVisible()
  expect((await kept()).entityPopulationFields).toEqual([
    { id: 'orders', target: 'orders', relation: 'customer' },
    { id: 'open-orders', target: 'orders', expression: 'orders.open-orders' },
  ])

  // Led back by the relation field again, it says that and no formula.
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  await form.getByLabel('Relation field that leads back to entity field 3').selectOption({ label: 'customer' })
  await expect(form.getByLabel('Formula of entity field 3')).toHaveCount(0)
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(entityFields.locator('tbody tr').last()).toHaveText(/open-orders\s*none\s*Population\s*Orders[\s\S]*each led back by its\s*customer/)
  expect((await kept()).entityPopulationFields[1]).toEqual({ id: 'open-orders', target: 'orders', relation: 'customer' })
})
