import { expect, test } from '../support/app.ts'

// Some of the members of a population, said once as a subset. It is one of the fields a
// population says of all its entities: the page of the population lists it among them, the
// form that changes the population holds it as a row that is typed, moved, and taken away
// like the others, and the form that adds a population field writes one.

test('a subset is a population field: listed, changed, moved, added, and taken away in the forms', async ({ page, request }) => {
  const subsets = [
    { id: 'open-orders', name: 'Open orders', target: 'orders', expression: 'members().where(is-open)' },
    { id: 'large-open-orders', target: 'orders', expression: 'members().open-orders.where(greater-than(amount, 100))' },
  ]
  const defined = await request.put('/api/semantic/populations/orders', {
    data: {
      definition: {
        singularId: 'order',
        pluralId: 'orders',
        singularName: 'Order',
        pluralName: 'Orders',
        entityAttributeFields: [
          { id: 'id', kind: 'integer' },
          { id: 'status', kind: 'text' },
          { id: 'amount', kind: 'number' },
          { id: 'is-open', kind: 'boolean', expression: 'equals(status, "open")' },
          { id: 'is-rush', kind: 'boolean' },
        ],
        keyFields: ['id'],
        populationSegmentFields: [{ id: 'status', kind: 'text', expression: 'status' }],
        populationSubsetFields: subsets,
        populationAttributeFields: [
          { id: 'order-count', kind: 'integer', expression: 'members().count()' },
          { id: 'open-count', kind: 'integer', expression: 'members().open-orders.count()' },
        ],
        populationFieldOrder: ['open-orders', 'status', 'open-count', 'large-open-orders', 'order-count'],
      },
    },
  })
  expect(defined.status(), await defined.text()).toBe(200)
  const kept = async () =>
    (await (await request.get('/api/semantic?expressions=text')).json()).populations.find(
      (each: { pluralId: string }) => each.pluralId === 'orders',
    )

  // The page lists every population field in the order the population says, the subsets among them, each with its
  // type and its formula as it is written.
  await page.goto('/semantic-layer/populations/orders?tab=definition')
  const populationFields = page.getByRole('table', { name: 'Population fields' })
  await expect(populationFields.locator('tbody tr')).toHaveText([
    /open-orders\s*Open orders\s*Subset\s*Some of them\s*formula\s*members\(\)\.where\(is-open\)/,
    /status\s*none\s*Segment\s*Text\s*formula\s*status/,
    /open-count\s*none\s*Attribute\s*Integer\s*formula\s*members\(\)\.open-orders\.count\(\)/,
    /large-open-orders\s*none\s*Subset\s*Some of them\s*formula\s*members\(\)\.open-orders\.where\(greater-than\(amount, 100\)\)/,
    /order-count\s*none\s*Attribute\s*Integer\s*formula\s*members\(\)\.count\(\)/,
  ])

  // The form of the population holds each as a row. A subset says its type and its formula, and holds no kind of
  // value: it is some of the orders themselves. Changed for something else, the population keeps them as they were.
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  const form = page.getByRole('dialog', { name: 'Change population orders' })
  await expect(form.getByLabel('Type of population field 1')).toHaveValue('subset')
  await expect(form.getByLabel('Name of population field 1')).toHaveValue('Open orders')
  await expect(form.getByLabel('Formula of population field 1')).toHaveValue('members().where(is-open)')
  await expect(form.getByLabel('Kind of population field 1')).toHaveCount(0)
  await expect(form.getByLabel('Values of population field 1')).toHaveCount(0)
  await expect(form.getByLabel('Formula of population field 3')).toHaveValue('members().open-orders.count()')
  await form.getByLabel(/^Plural name\s*Optional$/).fill('All orders')
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByRole('heading', { name: 'All orders', exact: true })).toBeVisible()
  expect((await kept()).pluralName).toBe('All orders')
  expect((await kept()).populationSubsetFields).toEqual(subsets)
  expect((await kept()).populationFieldOrder).toEqual(['open-orders', 'status', 'open-count', 'large-open-orders', 'order-count'])

  // A row is made a subset by its type, takes its formula, and is moved among the others. What the formula gives
  // has to be some of the orders: a number of them is refused in the server's words, and the form stays open.
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  await form.getByRole('button', { name: 'Add population field' }).click()
  await form.getByLabel('ID of population field 6').fill('rush-orders')
  await form.getByLabel('Type of population field 6').selectOption({ label: 'Subset' })
  await expect(form.getByLabel('Kind of population field 6')).toHaveCount(0)
  await form.getByLabel('Formula of population field 6').fill('members().count()')
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(form.getByRole('alert')).toContainText(
    "Field 'rush-orders' of population 'orders' is some of its members, and its expression gives Integer for all the members " +
      'together. A subset starts from the members at hand, as members().where(...) does.',
  )
  await form.getByLabel('Formula of population field 6').fill('members().where(is-rush)')
  await form.getByRole('button', { name: 'Move population field 6 up' }).click()
  await expect(form.getByLabel('ID of population field 5')).toHaveValue('rush-orders')
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(populationFields.locator('tbody tr')).toHaveCount(6)
  await expect(populationFields.locator('tbody tr').nth(4)).toHaveText(
    /rush-orders\s*none\s*Subset\s*Some of them\s*formula\s*members\(\)\.where\(is-rush\)/,
  )
  expect((await kept()).populationSubsetFields).toEqual([...subsets, { id: 'rush-orders', target: 'orders', expression: 'members().where(is-rush)' }])
  expect((await kept()).populationFieldOrder).toEqual(['open-orders', 'status', 'open-count', 'large-open-orders', 'rush-orders', 'order-count'])

  // The form that adds a population field writes a subset from a field that is true or false, and takes one that
  // is typed, which asks for no kind of value. Something said of all of them is then asked of the subset.
  await page.getByRole('button', { name: 'Add a population field' }).click()
  const field = page.getByRole('dialog', { name: 'New population field of All orders' })
  await field.getByLabel('What it says').selectOption({ label: 'Those a field holds for' })
  await expect(field.getByLabel('Field', { exact: true }).locator('option')).toHaveText(['is-open', 'is-rush'])
  await field.getByLabel('Field', { exact: true }).selectOption('is-rush')
  await expect(field.getByText(/Its formula is\s*members\(\)\.where\(is-rush\)/)).toBeVisible()
  await field.getByLabel('What it says').selectOption('subset-formula')
  await expect(field.getByLabel('Kind', { exact: true })).toHaveCount(0)
  await expect(field.getByLabel('Formula', { exact: true })).toHaveAttribute('placeholder', 'members().where(equals(status, "open"))')
  await field.getByLabel('ID', { exact: true }).fill('open-rush-orders')
  await field.getByLabel('Formula', { exact: true }).fill('members().open-orders.rush-orders')
  await expect(field.getByText(/as in members\(\)\.open-rush-orders\.count\(\)/)).toBeVisible()
  await field.getByRole('button', { name: 'Add field' }).click()
  await expect(populationFields.locator('tbody tr')).toHaveCount(7)
  await expect(populationFields.locator('tbody tr').last()).toHaveText(
    /open-rush-orders\s*none\s*Subset\s*Some of them\s*formula\s*members\(\)\.open-orders\.rush-orders/,
  )

  await page.getByRole('button', { name: 'Add a population field' }).click()
  await field.getByLabel('What it says').selectOption('attribute-formula')
  await field.getByLabel('Kind', { exact: true }).selectOption({ label: 'Integer' })
  await field.getByLabel('ID', { exact: true }).fill('open-rush-count')
  await field.getByLabel('Formula', { exact: true }).fill('members().open-rush-orders.count()')
  await field.getByRole('button', { name: 'Add field' }).click()
  await expect(populationFields.locator('tbody tr')).toHaveCount(8)

  // A subset that something still reads is not taken away, and the dialog says what reads it. One that nothing
  // reads is, and the others stay.
  await page.getByRole('button', { name: 'Remove population field open-rush-orders' }).click()
  let removal = page.getByRole('dialog', { name: 'Remove population field open-rush-orders' })
  await removal.getByRole('button', { name: 'Remove field' }).click()
  await expect(removal.getByRole('alert')).toContainText('open-rush-count')
  await removal.getByRole('button', { name: 'Cancel' }).click()
  await page.getByRole('button', { name: 'Remove population field open-rush-count' }).click()
  await page.getByRole('dialog', { name: 'Remove population field open-rush-count' }).getByRole('button', { name: 'Remove field' }).click()
  await expect(populationFields.locator('tbody tr')).toHaveCount(7)
  await page.getByRole('button', { name: 'Remove population field open-rush-orders' }).click()
  removal = page.getByRole('dialog', { name: 'Remove population field open-rush-orders' })
  await removal.getByRole('button', { name: 'Remove field' }).click()
  await expect(populationFields.locator('tbody tr')).toHaveCount(6)
  expect((await kept()).populationSubsetFields.map((each: { id: string }) => each.id)).toEqual(['open-orders', 'large-open-orders', 'rush-orders'])

  // A formula that names a subset with nothing before it is refused in the server's words, with what to write.
  await page.getByRole('button', { name: 'Add a population field' }).click()
  await field.getByLabel('What it says').selectOption('attribute-formula')
  await field.getByLabel('Kind', { exact: true }).selectOption({ label: 'Integer' })
  await field.getByLabel('ID', { exact: true }).fill('bare')
  await field.getByLabel('Formula', { exact: true }).fill('open-orders.count()')
  await field.getByRole('button', { name: 'Add field' }).click()
  await expect(field.getByRole('alert')).toContainText(
    "'open-orders' is a subset of population 'orders': some of its members. Say which members it is taken of, as in " +
      'members().open-orders. (At character 1.)',
  )
})

test('a population with no subset is saved without a list of them, and the last one taken away leaves none', async ({ page, request }) => {
  const defined = await request.put('/api/semantic/populations/orders', {
    data: {
      definition: {
        singularId: 'order',
        pluralId: 'orders',
        pluralName: 'Orders',
        entityAttributeFields: [
          { id: 'id', kind: 'integer' },
          { id: 'is-open', kind: 'boolean' },
        ],
        keyFields: ['id'],
        populationSubsetFields: [{ id: 'open-orders', target: 'orders', expression: 'members().where(is-open)' }],
      },
    },
  })
  expect(defined.status(), await defined.text()).toBe(200)
  const written = async () => (await (await request.get('/api/semantic/populations/orders/history?expressions=text')).json())[0].definition

  await page.goto('/semantic-layer/populations/orders?tab=definition')
  await page.getByRole('button', { name: 'Remove population field open-orders' }).click()
  await page.getByRole('dialog', { name: 'Remove population field open-orders' }).getByRole('button', { name: 'Remove field' }).click()
  await expect(page.getByText('Nothing is said of all of them yet.')).toBeVisible()
  expect(Object.keys(await written())).not.toContain('populationSubsetFields')

  // Changed in its form with nothing said of all of them, it is still written without the list.
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  const form = page.getByRole('dialog', { name: 'Change population orders' })
  await form.getByLabel(/^Plural name\s*Optional$/).fill('All orders')
  await form.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByRole('heading', { name: 'All orders', exact: true })).toBeVisible()
  expect(Object.keys(await written())).not.toContain('populationSubsetFields')
})
