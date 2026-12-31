import { expect, test } from '../support/app.ts'

// The Semantic Layer feature: it opens on the graph, populations are defined, changed and
// removed in forms, each with its two IDs and with formulas typed as lines of text, and the
// graph draws each population as a box with its fields when the box is opened.

const graphName = 'The populations of the semantic layer, and the relations between them'

test('populations are defined in forms and drawn in the graph the feature opens on', async ({
  page,
  request,
}) => {
  test.slow()
  await page.goto('/')
  await page.getByRole('link', { name: 'Semantic Layer' }).click()
  await expect(page).toHaveURL(/\/semantic-layer$/)
  await expect(page).toHaveTitle('Semantic Layer · AbcDw')
  await expect(page.getByRole('heading', { name: 'There is nothing to draw yet' })).toBeVisible()
  const list = page.getByRole('complementary', { name: 'Semantic layer' })
  await expect(list.getByRole('heading', { name: 'Populations', exact: true })).toBeVisible()
  await expect(list.getByText('There are no populations yet.')).toBeVisible()

  // A population, with the field that tells one of its entities from another. Each of its two IDs is suggested
  // from its name as the name is typed.
  await list.getByRole('button', { name: 'New', exact: true }).click()
  let form = page.getByRole('dialog', { name: 'New population' })
  await form.getByLabel(/^Singular name\s*Optional$/).fill('Customer')
  await expect(form.getByLabel('Singular ID', { exact: true })).toHaveValue('customer')
  await form.getByLabel(/^Plural name\s*Optional$/).fill('Customers')
  await expect(form.getByLabel('Plural ID', { exact: true })).toHaveValue('customers')
  await form.getByLabel(/^Description\s*Optional$/).fill('Someone who buys from us.')
  await form.getByLabel('ID of entity field 1').fill('customer-number')
  await expect(form.getByLabel('Type of entity field 1')).toHaveValue('attribute')
  await form.getByLabel('Kind of entity field 1').selectOption({ label: 'Integer' })
  await expect(form.getByLabel('Entity field 1 is part of the key')).toBeChecked()
  await form.getByRole('button', { name: 'Add field' }).click()
  await form.getByLabel('ID of entity field 2').fill('tags')
  await form.getByLabel('Form of entity field 2').selectOption({ label: 'List' })
  await form.getByLabel('Why').fill('First cut of sales.')
  await form.getByRole('button', { name: 'Define population' }).click()

  // It is addressed by its plural ID, and headed by its plural name.
  await expect(page).toHaveURL(/\/semantic-layer\/populations\/customers$/)
  await expect(page).toHaveTitle('customers · Semantic Layer · AbcDw')
  await expect(page.getByRole('heading', { name: 'Customers', exact: true })).toBeVisible()
  await expect(page.getByText(/population:\s*customers\s*· entity:\s*customer\s*\(Customer\)\s*· not mapped yet/)).toBeVisible()
  await expect(page.getByText('Someone who buys from us.')).toBeVisible()
  // Its fields are one list, each with its type and where it comes from, which is nowhere yet.
  const fields = page.getByRole('table', { name: 'Entity fields' })
  await expect(fields.locator('tbody tr')).toHaveText([
    /customer-number\s*none\s*Attribute\s*Integer\s*no dataset yet/,
    /tags\s*none\s*Attribute\s*List of text\s*no dataset yet/,
  ])

  // A second population that leads to the first. An ID that is typed stays as it was typed, whatever the name
  // comes to say. What does not hold together is said in the server's words.
  await list.getByRole('button', { name: 'New', exact: true }).click()
  form = page.getByRole('dialog', { name: 'New population' })
  await form.getByLabel('Singular ID', { exact: true }).fill('sales-order')
  await form.getByLabel('Plural ID', { exact: true }).fill('sales-orders')
  await form.getByLabel(/^Singular name\s*Optional$/).fill('Sales Order')
  await form.getByLabel(/^Plural name\s*Optional$/).fill('Sales Orders')
  await expect(form.getByLabel('Singular ID', { exact: true })).toHaveValue('sales-order')
  await expect(form.getByLabel('Plural ID', { exact: true })).toHaveValue('sales-orders')
  await form.getByLabel('ID of entity field 1').fill('order-number')
  for (const [index, id, kind] of [
    [2, 'status', 'Text'],
    [3, 'amount', 'Number'],
  ] as const) {
    await form.getByRole('button', { name: 'Add field' }).click()
    await form.getByLabel(`ID of entity field ${index}`).fill(id)
    await form.getByLabel(`Kind of entity field ${index}`).selectOption({ label: kind })
  }
  // A field of another type is a row of the same list, which chooses its type.
  await form.getByRole('button', { name: 'Add field' }).click()
  await form.getByLabel('ID of entity field 4').fill('customer')
  await form.getByLabel('Type of entity field 4').selectOption({ label: 'Relation' })
  await form.getByRole('button', { name: 'Define population' }).click()
  await expect(form.getByRole('alert')).toContainText("'' cannot be the ID of the entity that field 'customer' of entity 'sales-order' leads to.")
  // A relation leads to one of them, so the population is offered by what one of them is called.
  await form.getByLabel('Population that entity field 4 leads to one of').selectOption({ label: 'Customer' })
  await form.getByRole('button', { name: 'Define population' }).click()
  await expect(page).toHaveURL(/\/semantic-layer\/populations\/sales-orders$/)
  await expect(fields.locator('tbody tr').last()).toHaveText(
    /customer\s*none\s*Relation\s*Customer\s*no dataset yet\s*linked to the dataset of Customers, which is not named yet/,
  )

  // What is said of all of them together, in the same form: what they are told apart by, and what they come to.
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  form = page.getByRole('dialog', { name: 'Change population sales-orders' })
  await form.getByRole('button', { name: 'Add population field' }).click()
  await form.getByLabel('ID of population field 1').fill('status')
  await form.getByLabel('Type of population field 1').selectOption({ label: 'Segment' })
  await form.getByLabel('What population field 1 tells apart by').selectOption({ label: 'Text' })
  await form.getByLabel('Formula of population field 1').fill('status')
  await form.getByLabel('Values of population field 1').fill('open\nshipped')
  await form.getByRole('button', { name: 'Add population field' }).click()
  await form.getByLabel('ID of population field 2').fill('total-amount')
  await form.getByLabel('Kind of population field 2').selectOption({ label: 'Number' })
  await form.getByLabel('Formula of population field 2').fill('members().sum(amount)')
  await form.getByText('How a formula is written').click()
  await expect(form.getByText('Whether two values are the same.')).toBeVisible()
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByRole('table', { name: 'Population fields' }).locator('tbody tr')).toHaveText([
    /status\s*none\s*Segment\s*Text\s*open, shipped\s*formula\s*status/,
    /total-amount\s*none\s*Attribute\s*Number\s*formula\s*members\(\)\.sum\(amount\)/,
  ])

  // The list has the populations, each under what all of its entities are called.
  await expect(list.locator('.tree-link')).toHaveText(['Customers', 'Sales Orders'])

  // The first population is changed: it now leads to the many that lead to it, and to those of them a formula
  // takes. Its IDs stay. A formula that is no expression is refused with where it stops being one.
  await list.getByRole('link', { name: 'Customers' }).click()
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  form = page.getByRole('dialog', { name: 'Change population customers' })
  await expect(form.getByLabel('Singular ID', { exact: true })).toBeDisabled()
  await expect(form.getByLabel('Plural ID', { exact: true })).toBeDisabled()
  await expect(form.getByLabel('Singular ID', { exact: true })).toHaveValue('customer')
  await expect(form.getByLabel('Plural ID', { exact: true })).toHaveValue('customers')
  await expect(form.getByLabel('ID of entity field 2')).toHaveValue('tags')
  await form.getByRole('button', { name: 'Add field' }).click()
  await form.getByLabel('ID of entity field 3').fill('orders')
  await form.getByLabel('Type of entity field 3').selectOption({ label: 'Population' })
  // A population field leads to many of them, so the population is offered by what all of them are called.
  await form.getByLabel('Population that entity field 3 leads to many of').selectOption({ label: 'Sales Orders' })
  // Only one relation field leads back, so it is chosen. A field has no filter: it leads to all that lead back.
  await expect(form.getByLabel('Relation field that leads back to entity field 3')).toHaveValue('customer')
  await expect(form.getByLabel('Filter of entity field 3')).toHaveCount(0)
  // The open ones among them are a field of their own, which a formula takes of the orders.
  await form.getByRole('button', { name: 'Add field' }).click()
  await form.getByLabel('ID of entity field 4').fill('open-orders')
  await form.getByLabel('Type of entity field 4').selectOption({ label: 'Population' })
  await form.getByLabel('Population that entity field 4 leads to many of').selectOption({ label: 'Sales Orders' })
  await form.getByLabel('Relation field that leads back to entity field 4').selectOption({ label: 'A formula' })
  await form.getByLabel('Formula of entity field 4').fill('status = open')
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(form.getByRole('alert')).toContainText(
    "'status = open' is not an expression. The expression ends before that, and more follows. (At character 8.)",
  )
  await form.getByLabel('Formula of entity field 4').fill('orders.where(equals(status, "open"))')
  // A field is moved up and down among the others, whatever their types: the orders now stand between the two values.
  await expect(form.getByRole('button', { name: 'Move entity field 4 down' })).toBeDisabled()
  await expect(form.getByRole('button', { name: 'Move entity field 1 up' })).toBeDisabled()
  await form.getByRole('button', { name: 'Move entity field 3 up' }).click()
  await expect(form.getByLabel('ID of entity field 2')).toHaveValue('orders')
  await expect(form.getByLabel('ID of entity field 3')).toHaveValue('tags')
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(fields.locator('tbody tr')).toHaveText([
    /customer-number\s*none\s*Attribute\s*Integer/,
    /orders\s*none\s*Population\s*Sales Orders\s*linked to the dataset of Sales Orders, which is not named yet\s*each led back by its\s*customer/,
    /tags\s*none\s*Attribute\s*List of text/,
    /open-orders\s*none\s*Population\s*Sales Orders\s*formula\s*orders\.where\(equals\(status, "open"\)\)/,
  ])

  // What was saved is the definitions, with each expression as its tree. A population has its two IDs, and its
  // fields are kept by their level and their type, with the order across the types beside them where it is not one
  // type after the other. A field that leads to one names the singular ID, and one that leads to many the plural
  // ID. There is nothing else in the layer.
  const layer = await (await request.get('/api/semantic')).json()
  expect(Object.keys(layer)).toEqual(['populations', 'populationMappings'])
  expect(layer.populations.map((each: { singularId: string; pluralId: string }) => [each.singularId, each.pluralId])).toEqual([
    ['customer', 'customers'],
    ['sales-order', 'sales-orders'],
  ])
  expect(layer.populations[0].entityFieldOrder).toEqual(['customer-number', 'orders', 'tags', 'open-orders'])
  expect(layer.populations[1].entityFieldOrder).toBeUndefined()
  expect(layer.populations[0].keyFields).toEqual(['customer-number'])
  expect(layer.populations[0].entityAttributeFields[1]).toEqual({ id: 'tags', kind: 'text', forms: ['list'] })
  expect(layer.populations[1].entityRelationFields[0].target).toBe('customer')
  expect(layer.populations[0].entityPopulationFields[0].target).toBe('sales-orders')
  expect(layer.populations[0].entityPopulationFields[0]).toEqual({ id: 'orders', target: 'sales-orders', relation: 'customer' })
  expect(layer.populations[0].entityPopulationFields[1].expression).toEqual({
    piece: 'operation',
    operation: 'where',
    receiver: { piece: 'field', path: ['orders'] },
    arguments: [
      {
        piece: 'function',
        function: 'equals',
        arguments: [
          { piece: 'field', path: ['status'] },
          { piece: 'value', kind: 'text', text: 'open' },
        ],
      },
    ],
  })
  expect(layer.populations[1].populationSegmentFields[0].values).toEqual(['open', 'shipped'])
  const history = await (await request.get('/api/semantic/populations/customers/history')).json()
  expect(history.map((entry: { change: string; comment: string | null }) => [entry.change, entry.comment])).toEqual([
    ['Changed', null],
    ['Registered', 'First cut of sales.'],
  ])

  // The graph: a box for each population, and the relation as a line that names both of its sides.
  await list.getByRole('link', { name: 'Graph' }).click()
  await expect(page).toHaveURL(/\/semantic-layer$/)
  const drawing = page.getByRole('group', { name: graphName })
  const box = (title: string) => drawing.locator('.er-box', { has: page.locator('.er-title', { hasText: title }) })
  await expect(drawing.locator('.er-title')).toHaveText(['Customers', 'Sales Orders'])
  await expect(drawing.locator('.er-column')).toHaveCount(0)
  await expect(drawing.locator('.line-label')).toHaveText(['customer (orders, open-orders)'])
  await expect(drawing.locator('.mapped-dot.mapped')).toHaveCount(0)

  // The fields are shown box by box, or all at once, and the browser remembers which were open: those of each
  // one, and then what is said of all of them together.
  await drawing.getByRole('button', { name: 'Show the fields of Sales Orders' }).click()
  await expect(box('Sales Orders').locator('.er-column')).toHaveText([
    'order-number',
    'status',
    'amount',
    'customer',
    'status',
    'total-amount',
  ])
  await expect(box('Sales Orders').locator('.er-type')).toHaveText(['Text', 'Text', 'Number', '→ Customer', 'Text', 'Number'])
  // The text of something drawn begins with what pointing at it says.
  await expect(box('Sales Orders').locator('.er-tag')).toHaveText([/All Sales Orders$/])
  await expect(box('Sales Orders').locator('.er-mark')).toHaveText(['K'])
  await expect(box('Customers').locator('.er-column')).toHaveCount(0)
  await page.getByRole('button', { name: 'Show the fields', exact: true }).click()
  await expect(box('Customers').locator('.er-column')).toHaveText(['customer-number', 'orders', 'tags', 'open-orders'])
  await expect(box('Customers').locator('.er-type')).toHaveText(['Integer', '⇉ Sales Orders', 'List of text', '⇉ Sales Orders'])
  await drawing.getByRole('button', { name: 'Hide the fields of Sales Orders' }).click()
  await page.reload()
  await expect(box('Customers').locator('.er-column')).toHaveCount(4)
  await expect(box('Sales Orders').locator('.er-column')).toHaveCount(0)

  // A population in the graph leads to its page.
  await drawing.getByRole('link', { name: /^Population customers, which is not mapped yet/ }).click()
  await expect(page).toHaveURL(/\/semantic-layer\/populations\/customers$/)

  // What something else names cannot be removed, and the dialog says what names it.
  await page.getByRole('button', { name: 'Remove', exact: true }).click()
  let removal = page.getByRole('dialog', { name: 'Remove population customers' })
  await removal.getByRole('button', { name: 'Remove population' }).click()
  await expect(removal.getByRole('alert')).toContainText('sales-order')
  await removal.getByRole('button', { name: 'Cancel' }).click()

  // Taken apart in the order that leaves nothing naming what goes: the open orders, which are taken of the orders,
  // and then the orders.
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  form = page.getByRole('dialog', { name: 'Change population customers' })
  await form.getByRole('button', { name: 'Remove entity field 4' }).click()
  await form.getByRole('button', { name: 'Remove entity field 2' }).click()
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(fields.locator('tbody tr')).toHaveCount(2)

  // Something that is said of all sales orders is taken away from the page of the population, with why.
  await list.getByRole('link', { name: 'Sales Orders' }).click()
  const said = page.getByRole('table', { name: 'Population fields' })
  await page.getByRole('button', { name: 'Remove population field status' }).click()
  removal = page.getByRole('dialog', { name: 'Remove population field status' })
  await removal.getByLabel('Why').fill('Not needed after all.')
  await removal.getByRole('button', { name: 'Remove field' }).click()
  await expect(said.locator('tbody tr')).toHaveText([/total-amount\s*none\s*Attribute\s*Number\s*formula\s*members\(\)\.sum\(amount\)/])
  await expect(list.locator('.tree-link')).toHaveText(['Customers', 'Sales Orders'])
})

test('populations that lead to one another in a circle, and to themselves, are each given a place in the graph', async ({
  page,
  request,
}) => {
  const put = async (path: string, definition: unknown) => {
    const answer = await request.put(`/api/semantic${path}`, { data: { definition } })
    expect(answer.status(), await answer.text()).toBe(200)
  }
  // A salesperson has a manager and their customers, and a customer an account manager.
  await put('/populations/salespeople', {
    singularId: 'salesperson',
    pluralId: 'salespeople',
    singularName: 'Salesperson',
    pluralName: 'Salespeople',
    entityAttributeFields: [{ id: 'employee-number', kind: 'integer' }],
    entityRelationFields: [{ id: 'manager', target: 'salesperson' }],
    keyFields: ['employee-number'],
  })
  await put('/populations/customers', {
    singularId: 'customer',
    pluralId: 'customers',
    singularName: 'Customer',
    pluralName: 'Customers',
    entityAttributeFields: [{ id: 'customer-number', kind: 'integer' }],
    entityRelationFields: [{ id: 'account-manager', target: 'salesperson' }],
    keyFields: ['customer-number'],
  })
  // A field that leads to many names their population by its plural ID.
  await put('/populations/salespeople', {
    singularId: 'salesperson',
    pluralId: 'salespeople',
    singularName: 'Salesperson',
    pluralName: 'Salespeople',
    entityAttributeFields: [{ id: 'employee-number', kind: 'integer' }],
    entityRelationFields: [{ id: 'manager', target: 'salesperson' }],
    entityPopulationFields: [
      { id: 'customers', target: 'customers', relation: 'account-manager' },
      { id: 'reports', target: 'salespeople', relation: 'manager' },
    ],
    keyFields: ['employee-number'],
  })

  await page.goto('/semantic-layer')
  const drawing = page.getByRole('group', { name: graphName })
  await expect(drawing.locator('.er-title')).toHaveText(['Customers', 'Salespeople'])
  // Each relation is one line, which names the field of the other side that leads back to the many.
  await expect(drawing.locator('.line-label')).toHaveText(['account-manager (customers)', 'manager (reports)'])
  await expect(drawing.locator('.er-line')).toHaveCount(2)

  // Side by side, inside the drawing, and not on one another, in either layout.
  for (const layout of ['Horizontal', 'Vertical']) {
    await page.getByRole('button', { name: layout }).click()
    const width = Number(await drawing.getAttribute('width'))
    const height = Number(await drawing.getAttribute('height'))
    const places = await drawing.locator('.er-frame').evaluateAll((frames) =>
      frames.map((frame) => ({
        x: Number(frame.getAttribute('x')),
        y: Number(frame.getAttribute('y')),
        width: Number(frame.getAttribute('width')),
        height: Number(frame.getAttribute('height')),
      })),
    )
    expect(places).toHaveLength(2)
    for (const place of places) {
      expect(place.x).toBeGreaterThanOrEqual(0)
      expect(place.y).toBeGreaterThanOrEqual(0)
      expect(place.x + place.width).toBeLessThanOrEqual(width)
      expect(place.y + place.height).toBeLessThanOrEqual(height)
    }
    const [one, other] = places
    const apart =
      one.x + one.width < other.x || other.x + other.width < one.x || one.y + one.height < other.y || other.y + other.height < one.y
    expect(apart, `${layout}: ${JSON.stringify(places)}`).toBe(true)
  }
})

test('someone who only reads sees the semantic layer and is offered no way to change it', async ({ page, request }) => {
  const put = (path: string, definition: unknown) => request.put(`/api/semantic${path}`, { data: { definition } })
  expect(
    (
      await put('/populations/customers', {
        singularId: 'customer',
        pluralId: 'customers',
        singularName: 'Customer',
        pluralName: 'Customers',
        entityAttributeFields: [{ id: 'customer-number', kind: 'integer' }],
        keyFields: ['customer-number'],
      })
    ).status(),
  ).toBe(200)

  // What the page offers follows the role, which the shell says on its outermost element.
  await page.goto('/semantic-layer/populations/customers')
  await expect(page.getByRole('heading', { name: 'Customers', exact: true })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Change', exact: true })).toBeVisible()
  await page.locator('.app').evaluate((app) => app.classList.add('reads-only'))
  await expect(page.getByRole('button', { name: 'Change', exact: true })).toBeHidden()
  await expect(page.getByRole('button', { name: 'Remove', exact: true })).toBeHidden()
  await expect(page.getByRole('button', { name: 'Add a population field' })).toBeHidden()
  await expect(page.getByRole('complementary', { name: 'Semantic layer' }).getByRole('button', { name: 'New', exact: true })).toBeHidden()
  await expect(page.getByRole('table', { name: 'Entity fields' })).toContainText('customer-number')
})
