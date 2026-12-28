import { expect, test } from '../support/app.ts'

// The Semantic Layer feature: it opens on the graph, entities and populations are defined,
// changed and removed in forms, with formulas typed as lines of text, and the graph draws
// each entity as a box with its populations inside it and its fields when the box is opened.

const graphName = 'The entities of the semantic layer, their populations, and the relations between them'

test('entities and populations are defined in forms and drawn in the graph the feature opens on', async ({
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
  await expect(list.getByText('There are no entities yet.')).toBeVisible()

  // An entity, with the field that tells one from another.
  await list.getByRole('button', { name: 'New', exact: true }).click()
  let form = page.getByRole('dialog', { name: 'New entity' })
  await form.getByLabel('ID', { exact: true }).fill('customer')
  await form.getByLabel(/^Name\s*Optional$/).fill('Customer')
  await form.getByLabel(/^Description\s*Optional$/).fill('Someone who buys from us.')
  await form.getByLabel('ID of entity field 1').fill('customer-number')
  await expect(form.getByLabel('Type of entity field 1')).toHaveValue('attribute')
  await form.getByLabel('Kind of entity field 1').selectOption({ label: 'Integer' })
  await expect(form.getByLabel('Entity field 1 is part of the key')).toBeChecked()
  await form.getByRole('button', { name: 'Add field' }).click()
  await form.getByLabel('ID of entity field 2').fill('tags')
  await form.getByLabel('Form of entity field 2').selectOption({ label: 'List' })
  await form.getByLabel('Why').fill('First cut of sales.')
  await form.getByRole('button', { name: 'Define entity' }).click()

  await expect(page).toHaveURL(/\/semantic-layer\/entities\/customer$/)
  await expect(page).toHaveTitle('customer · Semantic Layer · AbcDw')
  await expect(page.getByRole('heading', { name: 'Customer', exact: true })).toBeVisible()
  await expect(page.getByText('Someone who buys from us.')).toBeVisible()
  // Its fields are one list, each with its type and where it comes from, which is nowhere yet.
  const fields = page.getByRole('table', { name: 'Entity fields' })
  await expect(fields.locator('tbody tr')).toHaveText([
    /customer-number\s*none\s*Attribute\s*Integer\s*no dataset yet/,
    /tags\s*none\s*Attribute\s*List of text\s*no dataset yet/,
  ])

  // A second entity that leads to the first. What does not hold together is said in the server's words.
  await list.getByRole('button', { name: 'New', exact: true }).click()
  form = page.getByRole('dialog', { name: 'New entity' })
  await form.getByLabel('ID', { exact: true }).fill('sales-order')
  await form.getByLabel(/^Name\s*Optional$/).fill('Sales Order')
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
  await form.getByRole('button', { name: 'Define entity' }).click()
  await expect(form.getByRole('alert')).toContainText("'' cannot be the ID of the entity that field 'customer' of entity 'sales-order' leads to.")
  await form.getByLabel('Entity that entity field 4 leads to').selectOption({ label: 'Customer' })
  await form.getByRole('button', { name: 'Define entity' }).click()
  await expect(page).toHaveURL(/\/semantic-layer\/entities\/sales-order$/)
  await expect(fields.locator('tbody tr').last()).toHaveText(
    /customer\s*none\s*Relation\s*Customer\s*no dataset yet\s*linked to the dataset of Customer, which is not named yet/,
  )

  // A population of it, from its page. An expression that is none is refused with where it stops being one.
  await page.getByRole('button', { name: 'Define a population of it' }).click()
  form = page.getByRole('dialog', { name: 'New population' })
  await expect(form.getByLabel('Comprised of')).toHaveValue('sales-order')
  await form.getByLabel('ID', { exact: true }).fill('open-sales-orders')
  await form.getByLabel(/^Name\s*Optional$/).fill('Open Sales Orders')
  await form.getByLabel('Condition').fill('status = open')
  await form.getByRole('button', { name: 'Add segment field' }).click()
  await form.getByLabel('ID of segment field 1').fill('status')
  await form.getByLabel('Formula of segment field 1').fill('status')
  await form.getByLabel('Values of segment field 1').fill('open\nshipped')
  await form.getByRole('button', { name: 'Add attribute field' }).click()
  await form.getByLabel('ID of attribute field 1').fill('total-amount')
  await form.getByLabel('Kind of attribute field 1').selectOption({ label: 'Number' })
  await form.getByLabel('Formula of attribute field 1').fill('sum(amount)')
  await form.getByText('How a formula is written').click()
  await expect(form.getByText('Whether two values are the same.')).toBeVisible()
  await form.getByRole('button', { name: 'Define population' }).click()
  await expect(form.getByRole('alert')).toContainText(
    "'status = open' is not an expression. The expression ends before that, and more follows. (At character 8.)",
  )
  await form.getByLabel('Condition').fill('equals(status, "open")')
  await form.getByRole('button', { name: 'Define population' }).click()

  await expect(page).toHaveURL(/\/semantic-layer\/populations\/open-sales-orders$/)
  await expect(page.getByRole('heading', { name: 'Open Sales Orders', exact: true })).toBeVisible()
  await expect(page.getByText('equals(status, "open")')).toBeVisible()
  await expect(page.getByRole('table', { name: 'Population fields' }).locator('tbody tr')).toHaveText([
    /status\s*none\s*Segment\s*Text\s*open, shipped\s*formula\s*status/,
    /total-amount\s*none\s*Attribute\s*Number\s*formula\s*sum\(amount\)/,
  ])

  // The list has the entities, each with its populations under it.
  await expect(list.locator('.tree-link')).toHaveText(['Customer', 'Sales Order', 'Open Sales Orders'])

  // The first entity is changed: it now leads to the many that lead to it. Its ID stays.
  await list.getByRole('link', { name: 'Customer' }).click()
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  form = page.getByRole('dialog', { name: 'Change entity customer' })
  await expect(form.getByLabel('ID', { exact: true })).toBeDisabled()
  await expect(form.getByLabel('ID of entity field 2')).toHaveValue('tags')
  await form.getByRole('button', { name: 'Add field' }).click()
  await form.getByLabel('ID of entity field 3').fill('orders')
  await form.getByLabel('Type of entity field 3').selectOption({ label: 'Population' })
  await form.getByLabel('Population that entity field 3 leads to').selectOption({ label: 'Open Sales Orders' })
  // Only one relation field leads back, so it is chosen.
  await expect(form.getByLabel('Relation field that leads back to entity field 3')).toHaveValue('customer')
  // A field is moved up and down among the others, whatever their types: it now stands between the two values.
  await expect(form.getByRole('button', { name: 'Move entity field 3 down' })).toBeDisabled()
  await expect(form.getByRole('button', { name: 'Move entity field 1 up' })).toBeDisabled()
  await form.getByRole('button', { name: 'Move entity field 3 up' }).click()
  await expect(form.getByLabel('ID of entity field 2')).toHaveValue('orders')
  await expect(form.getByLabel('ID of entity field 3')).toHaveValue('tags')
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(fields.locator('tbody tr')).toHaveText([
    /customer-number\s*none\s*Attribute\s*Integer/,
    /orders\s*none\s*Population\s*Open Sales Orders\s*linked to the dataset of Sales Order, which is not named yet\s*each led back by its\s*customer/,
    /tags\s*none\s*Attribute\s*List of text/,
  ])

  // What was saved is the definitions, with each expression as its tree. The fields are kept by their type, with
  // the order across the types beside them where it is not one type after the other.
  const layer = await (await request.get('/api/semantic')).json()
  expect(layer.entities.map((each: { id: string }) => each.id)).toEqual(['customer', 'sales-order'])
  expect(layer.entities[0].fieldOrder).toEqual(['customer-number', 'orders', 'tags'])
  expect(layer.entities[1].fieldOrder).toBeUndefined()
  expect(layer.entities[0].keyFields).toEqual(['customer-number'])
  expect(layer.entities[0].attributeFields[1]).toEqual({ id: 'tags', kind: 'text', forms: ['list'] })
  expect(layer.populations[0].condition).toEqual({
    piece: 'function',
    function: 'equals',
    arguments: [
      { piece: 'field', path: ['status'] },
      { piece: 'value', kind: 'text', text: 'open' },
    ],
  })
  expect(layer.populations[0].segmentFields[0].values).toEqual(['open', 'shipped'])
  const history = await (await request.get('/api/semantic/entities/customer/history')).json()
  expect(history.map((entry: { change: string; comment: string | null }) => [entry.change, entry.comment])).toEqual([
    ['Changed', null],
    ['Registered', 'First cut of sales.'],
  ])

  // The graph: a box for each entity with its populations inside, and the relation as a line that
  // names both of its sides.
  await list.getByRole('link', { name: 'Graph' }).click()
  await expect(page).toHaveURL(/\/semantic-layer$/)
  const drawing = page.getByRole('group', { name: graphName })
  const box = (title: string) => drawing.locator('.er-box', { has: page.locator('.er-title', { hasText: title }) })
  await expect(drawing.locator('.er-title')).toHaveText(['Customer', 'Sales Order'])
  await expect(box('Sales Order').locator('.er-column')).toHaveText(['Open Sales Orders'])
  await expect(box('Customer').locator('.er-column')).toHaveCount(0)
  await expect(drawing.locator('.line-label')).toHaveText(['customer (orders)'])
  await expect(drawing.locator('.mapped-dot.mapped')).toHaveCount(0)

  // The fields are shown box by box, or all at once, and the browser remembers which were open.
  await drawing.getByRole('button', { name: 'Show the fields of Sales Order' }).click()
  await expect(box('Sales Order').locator('.er-column')).toHaveText([
    'Open Sales Orders',
    'order-number',
    'status',
    'amount',
    'customer',
  ])
  await expect(box('Sales Order').locator('.er-type')).toHaveText(['Text', 'Text', 'Number', '→ Customer'])
  await expect(box('Sales Order').locator('.er-mark')).toHaveText(['K'])
  await expect(box('Customer').locator('.er-column')).toHaveCount(0)
  await page.getByRole('button', { name: 'Show the fields', exact: true }).click()
  await expect(box('Customer').locator('.er-column')).toHaveText(['customer-number', 'orders', 'tags'])
  await expect(box('Customer').locator('.er-type')).toHaveText(['Integer', '⇉ Open Sales Orders', 'List of text'])
  await drawing.getByRole('button', { name: 'Hide the fields of Sales Order' }).click()
  await page.reload()
  await expect(box('Customer').locator('.er-column')).toHaveCount(3)
  await expect(box('Sales Order').locator('.er-column')).toHaveText(['Open Sales Orders'])

  // A population in the graph leads to its page, and an entity to its own.
  await drawing.getByRole('link', { name: /^Population open-sales-orders, which is not mapped yet/ }).click()
  await expect(page).toHaveURL(/\/semantic-layer\/populations\/open-sales-orders$/)
  await page.goBack()
  await drawing.getByRole('link', { name: /^Entity customer, which is not mapped yet/ }).click()
  await expect(page).toHaveURL(/\/semantic-layer\/entities\/customer$/)

  // What something else names cannot be removed, and the dialog says what names it.
  await page.getByRole('button', { name: 'Remove', exact: true }).click()
  let removal = page.getByRole('dialog', { name: 'Remove entity customer' })
  await removal.getByRole('button', { name: 'Remove entity' }).click()
  await expect(removal.getByRole('alert')).toContainText('sales-order')
  await removal.getByRole('button', { name: 'Cancel' }).click()

  // Taken apart in the order that leaves nothing naming what goes.
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  form = page.getByRole('dialog', { name: 'Change entity customer' })
  await form.getByRole('button', { name: 'Remove entity field 2' }).click()
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(fields.locator('tbody tr')).toHaveCount(2)
  await list.getByRole('link', { name: 'Open Sales Orders' }).click()
  await page.getByRole('button', { name: 'Remove', exact: true }).click()
  removal = page.getByRole('dialog', { name: 'Remove population open-sales-orders' })
  await removal.getByLabel('Why').fill('Not needed after all.')
  await removal.getByRole('button', { name: 'Remove population' }).click()
  await expect(page).toHaveURL(/\/semantic-layer\/entities\/sales-order$/)
  await expect(page.getByText('No population is comprised of it yet.')).toBeVisible()
  await expect(list.locator('.tree-link')).toHaveText(['Customer', 'Sales Order'])
})

test('entities that lead to one another in a circle, and to themselves, are each given a place in the graph', async ({
  page,
  request,
}) => {
  const put = async (path: string, definition: unknown) => {
    const answer = await request.put(`/api/semantic${path}`, { data: { definition } })
    expect(answer.status(), await answer.text()).toBe(200)
  }
  // A salesperson has a manager, a customer an account manager, and the salespeople their top customers.
  await put('/entities/salesperson', {
    id: 'salesperson',
    name: 'Salesperson',
    attributeFields: [{ id: 'employee-number', kind: 'integer' }],
    relationFields: [{ id: 'manager', target: 'salesperson' }],
    keyFields: ['employee-number'],
  })
  await put('/entities/customer', {
    id: 'customer',
    name: 'Customer',
    attributeFields: [{ id: 'customer-number', kind: 'integer' }],
    relationFields: [{ id: 'account-manager', target: 'salesperson' }],
    keyFields: ['customer-number'],
  })
  await put('/populations/salespeople', {
    id: 'salespeople',
    name: 'Salespeople',
    comprisedOf: 'salesperson',
    relationFields: [{ id: 'top-customers', target: 'customer', forms: ['list'] }],
  })

  await page.goto('/semantic-layer')
  const drawing = page.getByRole('group', { name: graphName })
  await expect(drawing.locator('.er-title')).toHaveText(['Customer', 'Salesperson'])
  await expect(drawing.locator('.line-label')).toHaveText(['account-manager', 'manager', 'top-customers'])
  // What the population says of all its members is the dashed line, without a crow's foot.
  await expect(drawing.locator('.er-line')).toHaveCount(3)
  await expect(drawing.locator('.er-line.of-population')).toHaveCount(1)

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
      await put('/entities/customer', {
        id: 'customer',
        name: 'Customer',
        attributeFields: [{ id: 'customer-number', kind: 'integer' }],
        keyFields: ['customer-number'],
      })
    ).status(),
  ).toBe(200)
  expect((await put('/populations/customers', { id: 'customers', name: 'Customers', comprisedOf: 'customer' })).status()).toBe(200)

  // What the page offers follows the role, which the shell says on its outermost element.
  await page.goto('/semantic-layer/entities/customer')
  await expect(page.getByRole('heading', { name: 'Customer', exact: true })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Change', exact: true })).toBeVisible()
  await page.locator('.app').evaluate((app) => app.classList.add('reads-only'))
  await expect(page.getByRole('button', { name: 'Change', exact: true })).toBeHidden()
  await expect(page.getByRole('button', { name: 'Remove', exact: true })).toBeHidden()
  await expect(page.getByRole('button', { name: 'Define a population of it' })).toBeHidden()
  await expect(page.getByRole('complementary', { name: 'Semantic layer' }).getByRole('button', { name: 'New', exact: true })).toBeHidden()
  await expect(page.getByRole('table', { name: 'Populations' })).toContainText('Customers')
})
