import { expect, test } from '../support/app.ts'

// What an entity says of all its things together, its universal population: the entity is
// headed by what they are called together, its page says what is known of each one and what
// is said of all of them, and a population of them shows the fields it has from there.

const graphName = 'The entities of the semantic layer, their populations, and the relations between them'

test('an entity is headed by what all its things are called, and its populations show what they inherit', async ({
  page,
  request,
}) => {
  test.slow()
  const put = async (path: string, definition: unknown) => {
    const answer = await request.put(`/api/semantic${path}`, { data: { definition } })
    expect(answer.status(), await answer.text()).toBe(200)
  }
  await put('/entities/customer', {
    id: 'customer',
    name: 'Customer',
    attributeFields: [{ id: 'customer-number', kind: 'integer' }],
    keyFields: ['customer-number'],
  })
  await put('/entities/sales-order', {
    id: 'sales-order',
    name: 'Sales Order',
    attributeFields: [
      { id: 'order-number', kind: 'integer' },
      { id: 'status', kind: 'text' },
      { id: 'amount', kind: 'number' },
    ],
    relationFields: [{ id: 'customer', target: 'customer' }],
    keyFields: ['order-number'],
    universalPopulation: {
      name: 'Sales Orders',
      description: 'Every order a customer placed.',
      segmentFields: [{ id: 'status', kind: 'text', expression: 'status' }],
      attributeFields: [
        { id: 'order-count', name: 'Number of orders', kind: 'integer', expression: 'count()' },
        { id: 'total-amount', kind: 'number', expression: 'sum(amount)' },
      ],
    },
  })
  await put('/populations/open-sales-orders', {
    id: 'open-sales-orders',
    name: 'Open Sales Orders',
    comprisedOf: 'sales-order',
    condition: 'equals(status, "open")',
    attributeFields: [{ id: 'largest-amount', kind: 'number', expression: 'maximum(amount)' }],
  })

  // The list and the graph head an entity by what all its things are called together, and by
  // what one is called while they have no such name. The list finds it by either.
  await page.goto('/semantic-layer')
  const list = page.getByRole('complementary', { name: 'Semantic layer' })
  await expect(list.locator('.tree-link')).toHaveText(['Customer', 'Sales Orders', 'Open Sales Orders'])
  await list.getByRole('searchbox').fill('sales orders')
  await expect(list.locator('.tree-link')).toHaveText(['Sales Orders', 'Open Sales Orders'])
  await list.getByRole('searchbox').fill('')

  const drawing = page.getByRole('group', { name: graphName })
  const box = (title: string) => drawing.locator('.er-box', { has: page.locator('.er-title', { hasText: title }) })
  await expect(drawing.locator('.er-title')).toHaveText(['Customer', 'Sales Orders'])

  // An open box has the fields of each thing, and under words that say so what is said of all of them.
  await drawing.getByRole('button', { name: 'Show the fields of Sales Orders' }).click()
  await expect(box('Sales Orders').locator('.er-column')).toHaveText([
    'Open Sales Orders',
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
  await expect(box('Sales Orders').locator('.box-rule')).toHaveCount(2)
  // The box holds all its rows, and the line still leaves from the relation field.
  const frame = box('Sales Orders').locator('.er-frame')
  const bottom = Number(await frame.getAttribute('y')) + Number(await frame.getAttribute('height'))
  const lastRow = Number(await box('Sales Orders').locator('.er-column').last().getAttribute('y'))
  expect(lastRow).toBeLessThan(bottom)
  await expect(drawing.locator('.line-label')).toHaveText(['customer'])

  // The page of the entity: headed by all of them, with what is known of each one, what is said
  // of all of them together, and the populations of them.
  await list.getByRole('link', { name: 'Sales Orders', exact: true }).click()
  await expect(page).toHaveURL(/\/semantic-layer\/entities\/sales-order$/)
  await expect(page.getByRole('heading', { name: 'Sales Orders', exact: true })).toBeVisible()
  await expect(page.getByText(/entity:\s*sales-order\s*· each one: Sales Order\s*· not mapped yet/)).toBeVisible()
  await expect(page.getByRole('heading', { name: 'Entity Fields', exact: true })).toBeVisible()
  await expect(page.getByRole('heading', { name: 'Population Fields', exact: true })).toBeVisible()
  await expect(page.getByText('Every order a customer placed.')).toBeVisible()
  await expect(page.getByRole('table', { name: 'Entity fields' }).locator('tbody tr')).toHaveCount(4)
  await expect(page.getByRole('table', { name: 'Population fields' }).locator('tbody tr')).toHaveText([
    /status\s*none\s*Segment\s*Text\s*formula\s*status/,
    /order-count\s*Number of orders\s*Attribute\s*Integer\s*formula\s*count\(\)/,
    /total-amount\s*none\s*Attribute\s*Number\s*formula\s*sum\(amount\)/,
  ])
  await expect(page.getByRole('table', { name: 'Populations' })).toContainText('Open Sales Orders')

  // A population of them is said to be made of them, and has what is said of all of them
  // before its own, each such field with where it comes from.
  await list.getByRole('link', { name: 'Open Sales Orders' }).click()
  await expect(page.getByText(/population:\s*open-sales-orders\s*· comprised of\s*Sales Orders/)).toBeVisible()
  await expect(page.getByRole('table', { name: 'Population fields' }).locator('tbody tr')).toHaveText([
    /status\s*from Sales Orders\s*none\s*Segment\s*Text\s*formula\s*status/,
    /order-count\s*from Sales Orders\s*Number of orders\s*Attribute\s*Integer\s*formula\s*count\(\)/,
    /total-amount\s*from Sales Orders\s*none\s*Attribute\s*Number\s*formula\s*sum\(amount\)/,
    /largest-amount\s*none\s*Attribute\s*Number\s*formula\s*maximum\(amount\)/,
  ])
  await page.getByRole('table', { name: 'Population fields' }).getByRole('link', { name: 'Sales Orders' }).first().click()
  await expect(page).toHaveURL(/\/semantic-layer\/entities\/sales-order$/)

  // The form of an entity asks what all of them are called. An entity without that name gets one.
  await list.getByRole('link', { name: 'Customer', exact: true }).click()
  await expect(page.getByText('Nothing is said of all of them yet.')).toBeVisible()
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  let form = page.getByRole('dialog', { name: 'Change entity customer' })
  await expect(form.getByLabel(/^Name of all of them/)).toHaveValue('')
  await form.getByLabel(/^Name of all of them/).fill('Customers')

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
  await expect(page.getByText(/entity:\s*customer\s*· each one: Customer/)).toBeVisible()
  await expect(page.getByRole('table', { name: 'Entity fields' }).locator('tbody tr')).toHaveText([
    /customer-number\s*representation\s*none\s*Attribute\s*Integer\s*no dataset yet/,
    /tier\s*none\s*Attribute\s*Integer\s*formula\s*add\(customer-number, 1000\)/,
  ])
  await expect(list.locator('.tree-link')).toHaveText(['Customers', 'Sales Orders', 'Open Sales Orders'])

  // A population field is added in a form of its own: a count, which is said of all of them. An ID that is none is
  // refused in the server's words, and the form stays open with them.
  await page.getByRole('button', { name: 'Add a population field' }).click()
  const field = page.getByRole('dialog', { name: 'New population field of Customers' })
  await expect(field.getByLabel('What it says')).toHaveValue('count')
  await expect(field.getByText(/Its formula is\s*count\(\)/)).toBeVisible()
  await field.getByLabel('ID', { exact: true }).fill('Customer Count')
  await field.getByRole('button', { name: 'Add field' }).click()
  await expect(field.getByRole('alert')).toContainText('Customer Count')
  await field.getByLabel('ID', { exact: true }).fill('customer-count')
  await field.getByLabel(/^Name\s*Optional$/).fill('Number of customers')
  await field.getByLabel('Why').fill('To count them.')
  await field.getByRole('button', { name: 'Add field' }).click()
  const populationFields = page.getByRole('table', { name: 'Population fields' })
  await expect(populationFields.locator('tbody tr')).toHaveText([
    /customer-count\s*Number of customers\s*Attribute\s*Integer\s*formula\s*count\(\)/,
  ])

  // It is kept with the entity, as what it says of all its things, beside everything else the entity says.
  const kept = (await (await request.get('/api/semantic?expressions=text')).json()).entities.find(
    (each: { id: string }) => each.id === 'customer',
  )
  expect(kept.universalPopulation).toEqual({
    name: 'Customers',
    segmentFields: [],
    attributeFields: [{ id: 'customer-count', name: 'Number of customers', kind: 'integer', forms: [], expression: 'count()' }],
  })
  expect(kept.attributeFields.map((each: { id: string }) => each.id)).toEqual(['customer-number', 'tier'])
  expect(kept.representationField).toBe('customer-number')
  const changes = await (await request.get('/api/semantic/entities/customer/history')).json()
  expect(changes[0].comment).toBe('To count them.')

  // And it is taken away again where it is declared.
  await page.getByRole('button', { name: 'Remove population field customer-count' }).click()
  const taking = page.getByRole('dialog', { name: 'Remove population field customer-count' })
  await taking.getByRole('button', { name: 'Remove field' }).click()
  await expect(page.getByText('Nothing is said of all of them yet.')).toBeVisible()

  // Changing an entity in the form keeps what it says of all of them, also when the name is taken away.
  await list.getByRole('link', { name: 'Sales Orders', exact: true }).click()
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  form = page.getByRole('dialog', { name: 'Change entity sales-order' })
  await expect(form.getByLabel(/^Name of all of them/)).toHaveValue('Sales Orders')
  await form.getByLabel(/^Name of all of them/).fill('')
  // The form holds what is said of all of them too, each field with its type, and takes another: a segment,
  // which tells them apart by what its formula says each one has, here the customer it leads to.
  await expect(form.getByLabel('ID of population field 1')).toHaveValue('status')
  await expect(form.getByLabel('Type of population field 1')).toHaveValue('segment')
  await expect(form.getByLabel('Formula of population field 3')).toHaveValue('sum(amount)')
  await form.getByRole('button', { name: 'Add population field' }).click()
  await form.getByLabel('ID of population field 4').fill('by-customer')
  await form.getByLabel('Type of population field 4').selectOption({ label: 'Segment' })
  await form.getByLabel('What population field 4 tells apart by').selectOption({ label: 'An entity' })
  await form.getByLabel('Entity of population field 4').selectOption({ label: 'Customer' })
  await form.getByLabel('Formula of population field 4').fill('customer')
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByRole('heading', { name: 'Sales Order', exact: true })).toBeVisible()
  await expect(page.getByRole('table', { name: 'Population fields' }).locator('tbody tr')).toHaveCount(4)
  await expect(page.getByRole('table', { name: 'Population fields' }).locator('tbody tr').last()).toHaveText(
    /by-customer\s*none\s*Segment\s*Customer\s*formula\s*customer/,
  )

  const layer = await (await request.get('/api/semantic?expressions=text')).json()
  const named = Object.fromEntries(
    layer.entities.map((each: { id: string; universalPopulation?: unknown }) => [each.id, each.universalPopulation]),
  )
  expect(named.customer).toEqual({ name: 'Customers', segmentFields: [], attributeFields: [] })
  const customer = layer.entities.find((each: { id: string }) => each.id === 'customer')
  expect(customer.representationField).toBe('customer-number')
  expect(customer.attributeFields[1]).toEqual({ id: 'tier', kind: 'integer', forms: [], expression: 'add(customer-number, 1000)' })
  expect(named['sales-order']).toMatchObject({
    description: 'Every order a customer placed.',
    segmentFields: [
      { id: 'status', expression: 'status' },
      { id: 'by-customer', target: 'customer', expression: 'customer' },
    ],
    attributeFields: [
      { id: 'order-count', expression: 'count()' },
      { id: 'total-amount', expression: 'sum(amount)' },
    ],
  })
  expect(named['sales-order'].name).toBeUndefined()
  // The new segment stands after the attributes, so the order across the types is kept beside the fields.
  expect(named['sales-order'].fieldOrder).toEqual(['status', 'order-count', 'total-amount', 'by-customer'])
})
