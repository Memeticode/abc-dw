import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// A population field whose formula is typed: what all the orders say by more than one thing
// they come to, and what tells them apart by a condition. The form asks for the formula and
// the kind of value it gives, the server says whether it holds together, and the Entities view
// works it out over whichever orders are asked.

test('a population field is added as a formula that is typed, and is worked out over whichever members are asked', async ({
  app,
  page,
  request,
}) => {
  test.slow()
  // Five orders in a table whose columns are named nothing like the fields: they come to 62 together.
  sql(
    readEnvironment(),
    `
    CREATE TABLE reference.sale (sale_key int NOT NULL PRIMARY KEY, state varchar(10), net decimal(12, 2));
    GRANT SELECT ON reference.sale TO abcdw_consumer;
    INSERT INTO reference.sale VALUES (101, 'open', 10), (102, 'open', 20), (103, 'shipped', 20), (104, 'open', 5), (105, 'open', 7);
    `,
    app.database,
  )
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
        ],
        keyFields: ['id'],
        populationAttributeFields: [
          { id: 'order-count', kind: 'integer', expression: 'members().count()' },
          { id: 'total-amount', kind: 'number', expression: 'members().sum(amount)' },
        ],
      },
      mapping: {
        population: 'orders',
        core: {
          dataset: { schema: 'reference', name: 'sale' },
          fields: [
            { field: 'id', column: { name: 'sale_key' } },
            { field: 'status', column: { name: 'state' } },
            { field: 'amount', column: { name: 'net' } },
          ],
        },
      },
    },
  })
  expect(defined.status(), await defined.text()).toBe(200)

  await page.goto('/semantic-layer/populations/orders?tab=definition')
  const views = page.getByRole('navigation', { name: 'Views of the population' })
  const populationFields = page.getByRole('table', { name: 'Population fields' })
  await expect(populationFields.locator('tbody tr')).toHaveCount(2)

  // What is said of all of them can be a formula that is typed. The form then asks for the formula and for the
  // kind of value it gives, and says how one is written, with the functions there are.
  await page.getByRole('button', { name: 'Add a population field' }).click()
  const added = page.getByRole('dialog', { name: 'New population field of Orders' })
  await expect(added.getByLabel('Formula', { exact: true })).toHaveCount(0)
  await added.getByLabel('What it says').selectOption('attribute-formula')
  await expect(added.getByLabel('Field', { exact: true })).toHaveCount(0)
  await expect(added.getByLabel('Kind', { exact: true })).toHaveValue('number')
  await expect(added.getByLabel('Formula', { exact: true })).toHaveAttribute('placeholder', 'divide(total-amount, order-count)')
  await expect(added.getByText(/Its formula is/)).toHaveCount(0)
  await added.getByText('How a formula is written').click()
  await expect(added.getByText('The first number divided by the second: nothing when the second is zero or nothing.')).toBeVisible()
  await expect(added.getByText('divide(total-amount, order-count)', { exact: true })).toBeVisible()

  // What each order has is not set beside what all of them have: the server says so, and the form stays open.
  await added.getByLabel('ID', { exact: true }).fill('average-amount')
  await added.getByLabel('Formula', { exact: true }).fill('divide(amount, order-count)')
  await added.getByRole('button', { name: 'Add field' }).click()
  await expect(added.getByRole('alert')).toContainText(
    "The function 'divide' cannot set something each member has beside something of all the members together.",
  )

  // Outside a function that makes one of many, a name is another thing the orders say of all of them.
  await added.getByLabel('Formula', { exact: true }).fill('divide(total-amount, order-count)')
  await added.getByRole('button', { name: 'Add field' }).click()
  await expect(populationFields.locator('tbody tr').last()).toHaveText(
    /average-amount\s*none\s*Attribute\s*Number\s*formula\s*divide\(total-amount, order-count\)/,
  )

  // A condition of what they come to is true or false of all of them together.
  await page.getByRole('button', { name: 'Add a population field' }).click()
  await added.getByLabel('What it says').selectOption('attribute-formula')
  await added.getByLabel('Kind', { exact: true }).selectOption({ label: 'Boolean' })
  await added.getByLabel('ID', { exact: true }).fill('is-busy')
  await added.getByLabel('Formula', { exact: true }).fill('greater-than(order-count, 3)')
  await added.getByRole('button', { name: 'Add field' }).click()
  await expect(populationFields.locator('tbody tr').last()).toHaveText(
    /is-busy\s*none\s*Attribute\s*Boolean\s*formula\s*greater-than\(order-count, 3\)/,
  )

  // What tells them apart can be a formula that is typed too: a condition, which is offered as true or false first.
  await page.getByRole('button', { name: 'Add a population field' }).click()
  await added.getByLabel('What it says').selectOption('segment-formula')
  await expect(added.getByLabel('Kind', { exact: true })).toHaveValue('boolean')
  await expect(added.getByLabel('Formula', { exact: true })).toHaveAttribute('placeholder', 'greater-than(amount, 100)')
  await added.getByLabel('ID', { exact: true }).fill('is-large')
  await added.getByLabel('Formula', { exact: true }).fill('greater-than(amount, 10)')
  await added.getByRole('button', { name: 'Add field' }).click()
  await expect(populationFields.locator('tbody tr').last()).toHaveText(
    /is-large\s*none\s*Segment\s*Boolean\s*formula\s*greater-than\(amount, 10\)/,
  )

  // Each is kept as it was typed, with the kind that was chosen.
  const kept = (await (await request.get('/api/semantic?expressions=text')).json()).populations.find(
    (each: { pluralId: string }) => each.pluralId === 'orders',
  )
  expect(kept.populationAttributeFields.slice(2)).toEqual([
    { id: 'average-amount', kind: 'number', forms: [], expression: 'divide(total-amount, order-count)' },
    { id: 'is-busy', kind: 'boolean', forms: [], expression: 'greater-than(order-count, 3)' },
  ])
  expect(kept.populationSegmentFields).toMatchObject([{ id: 'is-large', kind: 'boolean', expression: 'greater-than(amount, 10)' }])

  // The Entities view works them out over all the orders: 62 over five orders, which are more than three.
  await views.getByRole('link', { name: 'Entities' }).click()
  const values = page.getByRole('group', { name: 'Population fields' })
  await expect(values.locator('figure')).toHaveText([/order-count\s*5/, /total-amount\s*62/, /average-amount\s*12\.4/, /is-busy\s*true/])

  // Narrowed to the orders the condition holds for, every total in a formula is of those: two orders of 20 each.
  // And to those it does not hold for: three that come to 22, a third of which does not end.
  await expect(values.getByLabel('is-large').locator('option')).toHaveText(['All', 'false', 'true'])
  await values.getByLabel('is-large').selectOption({ label: 'true' })
  await expect(values.locator('figure')).toHaveText([/order-count\s*2/, /total-amount\s*40/, /average-amount\s*20/, /is-busy\s*false/])
  await values.getByLabel('is-large').selectOption({ label: 'false' })
  await expect(values.locator('figure')).toHaveText([
    /order-count\s*3/,
    /total-amount\s*22/,
    /average-amount\s*7\.3333333333/,
    /is-busy\s*false/,
  ])
  await expect(page.getByRole('alert')).toHaveCount(0)
})
