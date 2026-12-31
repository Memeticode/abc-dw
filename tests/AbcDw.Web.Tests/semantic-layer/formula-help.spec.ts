import { expect, test } from '../support/app.ts'

// The help of a formula says how one is written and lists what there is to write. What stands
// before a dot is chosen, the members at hand or a field that leads somewhere, and the help
// then lists what can follow it and what a name between its brackets can be, read from the
// populations as they are, the one being changed as its form has it.

test('the help of a formula lists what can follow whatever stands before a dot', async ({ page, request }) => {
  const put = async (pluralId: string, definition: object) => {
    const saved = await request.put(`/api/semantic/populations/${pluralId}`, { data: { definition } })
    expect(saved.status(), await saved.text()).toBe(200)
  }
  const customers = {
    singularId: 'customer',
    pluralId: 'customers',
    singularName: 'Customer',
    pluralName: 'Customers',
    entityAttributeFields: [
      { id: 'id', kind: 'integer' },
      { id: 'name', kind: 'text' },
    ],
    keyFields: ['id'],
  }
  await put('customers', customers)
  await put('orders', {
    singularId: 'order',
    pluralId: 'orders',
    singularName: 'Order',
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
    populationAttributeFields: [
      { id: 'order-count', kind: 'integer', expression: 'members().count()' },
      { id: 'total-amount', kind: 'number', expression: 'members().sum(amount)' },
    ],
  })
  await put('customers', {
    ...customers,
    entityPopulationFields: [{ id: 'orders', target: 'orders', relation: 'customer' }],
    populationAttributeFields: [{ id: 'customer-count', kind: 'integer', expression: 'members().count()' }],
  })

  await page.goto('/semantic-layer/populations/customers?tab=definition')
  await page.getByRole('button', { name: 'Change', exact: true }).click()
  const form = page.getByRole('dialog', { name: 'Change population customers' })
  await form.getByText('How a formula is written').click()
  const before = form.getByLabel('What stands before the dot')
  const names = (label: string | RegExp) => form.getByRole('region', { name: label }).locator('dl > div')

  // The help is written in the spelling that says which members a total is made of.
  await expect(form.getByText('members().where(is-open).count()', { exact: true })).toBeVisible()

  // The members at hand come first: what can be done with them, what the population says of all of them by its
  // bare name, and the fields of one of them that a name between the brackets can be.
  await expect(before.locator('option')).toHaveText(['members(): whichever Customers are asked', 'orders: the Orders of one Customer'])
  await expect(before).toHaveValue('members()')
  await expect(names('After members() and a dot')).toHaveText([
    /^\.where\(condition\)Those of the entities for which a condition holds\./,
    /^\.count\(\)How many of the entities there are/,
    /^\.sum\(number\)/,
    /^\.average\(number\)/,
    /^\.minimum\(value\)/,
    /^\.maximum\(value\)/,
  ])
  await expect(names('By its bare name, without members()')).toHaveText([/^customer-countInteger, said of the same ones\.$/])
  await expect(names('Between the brackets, a field of one Customer')).toHaveText([/^idInteger$/, /^nameText$/, /^ordersLeads to many Orders$/])

  // A field that leads to many gives them: their subsets and what their population says of all of them follow the
  // dot, then what can be done with them, and between the brackets a name is a field of one of them.
  await before.selectOption('orders')
  await expect(names('After orders and a dot')).toHaveText([
    /^\.open-ordersA subset: some of them/,
    /^\.order-countInteger, worked out over them\.$/,
    /^\.total-amountNumber, worked out over them\.$/,
    /^\.where\(condition\)/,
    /^\.count\(\)/,
    /^\.sum\(number\)/,
    /^\.average\(number\)/,
    /^\.minimum\(value\)/,
    /^\.maximum\(value\)/,
  ])
  await expect(form.getByRole('region', { name: 'By its bare name, without members()' })).toHaveCount(0)
  await expect(names('Between the brackets, a field of one Order')).toHaveText([
    /^idInteger$/,
    /^statusText$/,
    /^amountNumber$/,
    /^is-openBoolean$/,
    /^customerLeads to one Customer$/,
  ])
  await expect(names('Functions').filter({ hasText: 'divide' })).toHaveText([/^divideThe first number divided by the second/])

  // The population being changed is read as the form has it: a field that is given another ID is offered by that
  // one, and what was chosen and is gone gives way to the members at hand.
  await form.getByLabel('ID of entity field 3').fill('purchases')
  await expect(before.locator('option')).toHaveText(['members(): whichever Customers are asked', 'purchases: the Orders of one Customer'])
  await expect(before).toHaveValue('members()')
  await expect(names('Between the brackets, a field of one Customer').last()).toHaveText(/^purchasesLeads to many Orders$/)
  await form.getByRole('button', { name: 'Cancel' }).click()

  // A field that leads to one entity gives that one, whose fields follow the dot. The form that adds a population
  // field has the same help where a formula is typed.
  await page.goto('/semantic-layer/populations/orders?tab=definition')
  await page.getByRole('button', { name: 'Add a population field' }).click()
  const field = page.getByRole('dialog', { name: 'New population field of Orders' })
  await expect(field.getByText('How a formula is written')).toHaveCount(0)
  await field.getByLabel('What it says').selectOption('subset-formula')
  await field.getByText('How a formula is written').click()
  const of = field.getByLabel('What stands before the dot')
  await expect(of.locator('option')).toHaveText(['members(): whichever Orders are asked', 'customer: the Customer of one Order'])
  await expect(field.getByRole('region', { name: 'After members() and a dot' }).locator('dl > div').first()).toHaveText(/^\.open-ordersA subset/)
  await of.selectOption('customer')
  await expect(field.getByRole('region', { name: 'After customer and a dot' }).locator('dl > div')).toHaveText([
    /^\.idInteger$/,
    /^\.nameText$/,
    /^\.ordersLeads to many Orders$/,
  ])
  await expect(field.getByRole('region', { name: /^Between the brackets/ })).toHaveCount(0)
})
