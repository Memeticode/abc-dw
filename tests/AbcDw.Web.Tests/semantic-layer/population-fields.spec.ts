import { expect, test } from '../support/app.ts'

// What a population says of all its entities together: the population is headed by what they
// are called together, and its page says what is known of each one and what is said of all of them.

const graphName = 'The populations of the semantic layer, and the relations between them'

test('a population is headed by what all its entities are called, and its page says what is said of all of them', async ({
  page,
  request,
}) => {
  test.slow()
  const put = async (path: string, definition: unknown) => {
    const answer = await request.put(`/api/semantic${path}`, { data: { definition } })
    expect(answer.status(), await answer.text()).toBe(200)
  }
  await put('/populations/customers', {
    singularId: 'customer',
    pluralId: 'customers',
    singularName: 'Customer',
    entityAttributeFields: [{ id: 'customer-number', kind: 'integer' }],
    keyFields: ['customer-number'],
  })
  await put('/populations/sales-orders', {
    singularId: 'sales-order',
    pluralId: 'sales-orders',
    singularName: 'Sales Order',
    pluralName: 'Sales Orders',
    description: 'Every order a customer placed.',
    entityAttributeFields: [
      { id: 'order-number', kind: 'integer' },
      { id: 'status', kind: 'text' },
      { id: 'amount', kind: 'number' },
    ],
    entityRelationFields: [{ id: 'customer', target: 'customer' }],
    keyFields: ['order-number'],
    populationSegmentFields: [{ id: 'status', kind: 'text', expression: 'status' }],
    populationAttributeFields: [
      { id: 'order-count', name: 'Number of orders', kind: 'integer', expression: 'members().count()' },
      { id: 'total-amount', kind: 'number', expression: 'members().sum(amount)' },
    ],
  })

  // The list and the graph head a population by what all its entities are called together, and by
  // its plural ID while they have no such name. The list finds it by a name and by an ID.
  await page.goto('/semantic-layer')
  const list = page.getByRole('complementary', { name: 'Semantic layer' })
  await expect(list.locator('.tree-link')).toHaveText(['customers', 'Sales Orders'])
  await list.getByRole('searchbox').fill('sales orders')
  await expect(list.locator('.tree-link')).toHaveText(['Sales Orders'])
  await list.getByRole('searchbox').fill('sales-order')
  await expect(list.locator('.tree-link')).toHaveText(['Sales Orders'])
  await list.getByRole('searchbox').fill('')

  const drawing = page.getByRole('group', { name: graphName })
  const box = (title: string) => drawing.locator('.er-box', { has: page.locator('.er-title', { hasText: title }) })
  await expect(drawing.locator('.er-title')).toHaveText(['customers', 'Sales Orders'])

  // An open box has the fields of each entity, and under words that say so what is said of all of them.
  await drawing.getByRole('button', { name: 'Show the fields of Sales Orders' }).click()
  await expect(box('Sales Orders').locator('.er-column')).toHaveText([
    'order-number',
    'status',
    'amount',
    'customer',
    'status',
    'order-count',
    'total-amount',
  ])
  // The text of something drawn begins with what pointing at it says.
  await expect(box('Sales Orders').locator('.er-tag')).toHaveText([/All Sales Orders$/])
  await expect(box('Sales Orders').locator('.er-type')).toHaveText([
    'Integer',
    'Text',
    'Number',
    '→ Customer',
    'Text',
    'Integer',
    'Number',
  ])
  await expect(box('Sales Orders').locator('.box-rule')).toHaveCount(1)
  // The box holds all its rows, and the line still leaves from the relation field.
  const frame = box('Sales Orders').locator('.er-frame')
  const bottom = Number(await frame.getAttribute('y')) + Number(await frame.getAttribute('height'))
  const lastRow = Number(await box('Sales Orders').locator('.er-column').last().getAttribute('y'))
  expect(lastRow).toBeLessThan(bottom)
  await expect(drawing.locator('.line-label')).toHaveText(['customer'])

  // The page of the population: headed by all of them, with its two IDs, what is known of each one, and
  // what is said of all of them together.
  await list.getByRole('link', { name: 'Sales Orders', exact: true }).click()
  await expect(page).toHaveURL(/\/semantic-layer\/populations\/sales-orders$/)
  await expect(page.getByRole('heading', { name: 'Sales Orders', exact: true })).toBeVisible()
  await expect(page.getByText(/population:\s*sales-orders\s*· entity:\s*sales-order\s*\(Sales Order\)\s*· not mapped yet/)).toBeVisible()
  await expect(page.getByRole('heading', { name: 'Entity Fields', exact: true })).toBeVisible()
  await expect(page.getByRole('heading', { name: 'Population Fields', exact: true })).toBeVisible()
  await expect(page.getByText('Every order a customer placed.')).toBeVisible()
  await expect(page.getByRole('table', { name: 'Entity fields' }).locator('tbody tr')).toHaveCount(4)
  await expect(page.getByRole('table', { name: 'Population fields' }).locator('tbody tr')).toHaveText([
    /status\s*none\s*Segment\s*Text\s*formula\s*status/,
    /order-count\s*Number of orders\s*Attribute\s*Integer\s*formula\s*members\(\)\.count\(\)/,
    /total-amount\s*none\s*Attribute\s*Number\s*formula\s*members\(\)\.sum\(amount\)/,
  ])

  // The form of a population asks what all of them are called. A population without that name gets one.
  await list.getByRole('link', { name: 'customers', exact: true }).click()
  await expect(page.getByRole('heading', { name: 'customers', exact: true })).toBeVisible()
  await expect(page.getByText('Nothing is said of all of them yet.')).toBeVisible()
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  let form = page.getByRole('dialog', { name: 'Change population customers' })
  await expect(form.getByLabel(/^Plural name\s*Optional$/)).toHaveValue('')
  await form.getByLabel(/^Plural name\s*Optional$/).fill('Customers')
  // The IDs of a population there is stay as they are, whatever its names come to say.
  await expect(form.getByLabel('Plural ID', { exact: true })).toHaveValue('customers')
  await expect(form.getByLabel('Plural ID', { exact: true })).toBeDisabled()

  // A field can be worked out by a formula from the others, in place of being read from a column, and
  // one field can stand for a customer where it is shown. A formula that does not hold is refused in words.
  await form.getByRole('button', { name: 'Add field' }).click()
  await form.getByLabel('ID of entity field 2').fill('tier')
  await form.getByLabel('Kind of entity field 2').selectOption({ label: 'Integer' })
  await form.getByLabel('Formula of entity field 2').fill('add(customer-number, "one")')
  await expect(form.getByText('Worked out by its formula')).toBeVisible()
  await form.getByLabel(/^Representation field/).selectOption('customer-number')
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(form.getByRole('alert')).toContainText("The function 'add' takes numbers, and was given Text.")
  await form.getByLabel('Formula of entity field 2').fill('add(customer-number, 1000)')
  await form.getByText('How a formula is written').click()
  await expect(form.getByText('What two or more numbers come to added up.')).toBeVisible()
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByRole('heading', { name: 'Customers', exact: true })).toBeVisible()
  await expect(page.getByText(/population:\s*customers\s*· entity:\s*customer\s*\(Customer\)/)).toBeVisible()
  await expect(page.getByRole('table', { name: 'Entity fields' }).locator('tbody tr')).toHaveText([
    /customer-number\s*representation\s*none\s*Attribute\s*Integer\s*no dataset yet/,
    /tier\s*none\s*Attribute\s*Integer\s*formula\s*add\(customer-number, 1000\)/,
  ])
  await expect(list.locator('.tree-link')).toHaveText(['Customers', 'Sales Orders'])

  // A population field is added in a form of its own: a count, which is said of all of them. An ID that is none is
  // refused in the server's words, and the form stays open with them.
  await page.getByRole('button', { name: 'Add a population field' }).click()
  const field = page.getByRole('dialog', { name: 'New population field of Customers' })
  await expect(field.getByLabel('What it says')).toHaveValue('count')
  await expect(field.getByText(/Its formula is\s*members\(\)\.count\(\)/)).toBeVisible()
  await field.getByLabel('ID', { exact: true }).fill('Customer Count')
  await field.getByRole('button', { name: 'Add field' }).click()
  await expect(field.getByRole('alert')).toContainText('Customer Count')
  await field.getByLabel('ID', { exact: true }).fill('customer-count')
  await field.getByLabel(/^Name\s*Optional$/).fill('Number of customers')
  await field.getByLabel('Why').fill('To count them.')
  await field.getByRole('button', { name: 'Add field' }).click()
  const populationFields = page.getByRole('table', { name: 'Population fields' })
  await expect(populationFields.locator('tbody tr')).toHaveText([
    /customer-count\s*Number of customers\s*Attribute\s*Integer\s*formula\s*members\(\)\.count\(\)/,
  ])

  // It is kept with the population, among what it says of all its entities, beside everything else it says.
  const kept = (await (await request.get('/api/semantic?expressions=text')).json()).populations.find(
    (each: { pluralId: string }) => each.pluralId === 'customers',
  )
  expect(kept.pluralName).toBe('Customers')
  expect(kept.populationSegmentFields).toEqual([])
  expect(kept.populationAttributeFields).toEqual([
    { id: 'customer-count', name: 'Number of customers', kind: 'integer', forms: [], expression: 'members().count()' },
  ])
  expect(kept.entityAttributeFields.map((each: { id: string }) => each.id)).toEqual(['customer-number', 'tier'])
  expect(kept.representationField).toBe('customer-number')
  const changes = await (await request.get('/api/semantic/populations/customers/history')).json()
  expect(changes[0].comment).toBe('To count them.')

  // And it is taken away again where it is declared.
  await page.getByRole('button', { name: 'Remove population field customer-count' }).click()
  const taking = page.getByRole('dialog', { name: 'Remove population field customer-count' })
  await taking.getByRole('button', { name: 'Remove field' }).click()
  await expect(page.getByText('Nothing is said of all of them yet.')).toBeVisible()

  // Changing a population in the form keeps what it says of all of them, also when the plural name is taken
  // away: it is then headed by its plural ID.
  await list.getByRole('link', { name: 'Sales Orders', exact: true }).click()
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  form = page.getByRole('dialog', { name: 'Change population sales-orders' })
  await expect(form.getByLabel(/^Plural name\s*Optional$/)).toHaveValue('Sales Orders')
  await form.getByLabel(/^Plural name\s*Optional$/).fill('')
  // The form holds what is said of all of them too, each field with its type, and takes another: a segment,
  // which tells them apart by what its formula says each one has, here the customer it leads to.
  await expect(form.getByLabel('ID of population field 1')).toHaveValue('status')
  await expect(form.getByLabel('Type of population field 1')).toHaveValue('segment')
  await expect(form.getByLabel('Formula of population field 3')).toHaveValue('members().sum(amount)')
  await form.getByRole('button', { name: 'Add population field' }).click()
  await form.getByLabel('ID of population field 4').fill('by-customer')
  await form.getByLabel('Type of population field 4').selectOption({ label: 'Segment' })
  await form.getByLabel('What population field 4 tells apart by').selectOption({ label: 'An entity' })
  await form.getByLabel('Population of population field 4').selectOption({ label: 'Customer' })
  await form.getByLabel('Formula of population field 4').fill('customer')
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByRole('heading', { name: 'sales-orders', exact: true })).toBeVisible()
  await expect(page.getByRole('table', { name: 'Population fields' }).locator('tbody tr')).toHaveCount(4)
  await expect(page.getByRole('table', { name: 'Population fields' }).locator('tbody tr').last()).toHaveText(
    /by-customer\s*none\s*Segment\s*Customer\s*formula\s*customer/,
  )

  const layer = await (await request.get('/api/semantic?expressions=text')).json()
  const named = Object.fromEntries(layer.populations.map((each: { pluralId: string }) => [each.pluralId, each]))
  expect(named.customers.pluralName).toBe('Customers')
  expect(named.customers.populationSegmentFields).toEqual([])
  expect(named.customers.populationAttributeFields).toEqual([])
  expect(named.customers.representationField).toBe('customer-number')
  expect(named.customers.entityAttributeFields[1]).toEqual({ id: 'tier', kind: 'integer', forms: [], expression: 'add(customer-number, 1000)' })
  // A segment that tells apart by entities names their population by its singular ID.
  expect(named['sales-orders']).toMatchObject({
    singularId: 'sales-order',
    description: 'Every order a customer placed.',
    populationSegmentFields: [
      { id: 'status', expression: 'status' },
      { id: 'by-customer', target: 'customer', expression: 'customer' },
    ],
    populationAttributeFields: [
      { id: 'order-count', expression: 'members().count()' },
      { id: 'total-amount', expression: 'members().sum(amount)' },
    ],
  })
  expect(named['sales-orders'].pluralName).toBeUndefined()
  // The new segment stands after the attributes, so the order across the types is kept beside the fields.
  expect(named['sales-orders'].populationFieldOrder).toEqual(['status', 'order-count', 'total-amount', 'by-customer'])
})
