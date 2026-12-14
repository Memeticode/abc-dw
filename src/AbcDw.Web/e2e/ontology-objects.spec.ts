import type { Page } from '@playwright/test'
import { expect, test } from './support/app.ts'
import { population, register, registerSales, relation, rule } from './support/ontology.ts'

// The objects of the ontology in the browser: registering each kind from its form, reading
// what an object says and what the others say of it, changing one, and its history.

/** The lists on the left of the feature. */
const lists = (page: Page) => page.getByRole('complementary', { name: 'Ontology' })

/** The box the documentation is written in. */
const documentation = (page: Page) => page.getByRole('textbox', { name: 'Documentation' })

/** What the page of an object says under one label of its definition. */
const fact = (page: Page, label: string) =>
  page
    .locator('.facts .values > div')
    .filter({ has: page.locator('dt', { hasText: new RegExp(`^${label}$`) }) })
    .locator('dd')

test('an ontology that holds nothing says so and offers the first population', async ({ page }) => {
  await page.goto('/ontology')

  await expect(page.getByText('Nothing is registered yet.')).toBeVisible()
  await expect(lists(page).getByText('There are no populations yet.')).toBeVisible()
  await expect(lists(page).getByText('There are no relations yet.')).toBeVisible()
  await expect(lists(page).getByText('There are no rules yet.')).toBeVisible()

  await page.getByRole('link', { name: 'Define the first population' }).click()

  await expect(page.getByRole('heading', { level: 2, name: 'New population' })).toBeVisible()
  await expect(page).toHaveTitle('New population · Ontology · AbcDw')
})

test('a population is registered from its form with both its names, under the ID its singular name suggests', async ({ page }) => {
  await page.goto('/ontology')
  await lists(page).getByRole('link', { name: 'New population' }).click()

  // Until something is said, the form says what it still needs.
  await expect(page.getByRole('button', { name: 'Register…' })).toBeDisabled()
  await expect(page.getByText('It still needs a name, a singular name, an ID.')).toBeVisible()

  // The population is called as a whole, and the ID follows what one of its members is called.
  await page.getByLabel('Name', { exact: true }).fill('Sales Orders')
  await expect(page.getByLabel('ID', { exact: true })).toHaveValue('')
  await expect(page.getByText('It still needs a singular name, an ID.')).toBeVisible()
  await page.getByLabel('Singular name').fill('Sales Order')
  await expect(page.getByLabel('ID', { exact: true })).toHaveValue('sales-order')
  await documentation(page).fill('# What it is\n\nAn order a **customer** placed.\n\n- placed\n- confirmed')

  // What is written can be looked at as it will be shown.
  await page.getByRole('button', { name: 'Preview' }).click()
  await expect(page.getByRole('heading', { level: 4, name: 'What it is' })).toBeVisible()
  await expect(page.getByRole('listitem').filter({ hasText: 'confirmed' })).toBeVisible()
  await page.getByRole('button', { name: 'Write' }).click()

  await page.getByLabel('Why').fill('Agreed with sales')
  await page.getByRole('button', { name: 'Register…' }).click()

  // Nothing is registered until the steps were shown.
  const dialog = page.getByRole('dialog', { name: 'Register population sales-order' })
  await expect(dialog.getByText('Insert 1 row into table ontology.object_revision')).toBeVisible()
  await dialog.getByRole('button', { name: 'Register', exact: true }).click()

  await expect(page).toHaveURL(/\/ontology\/objects\/sales-order$/)
  await expect(page).toHaveTitle('sales-order · Ontology · AbcDw')
  await expect(page.getByRole('heading', { level: 2, name: 'sales-order' })).toBeVisible()
  await expect(page.getByText('Sales Orders · revision 1 · registered')).toBeVisible()
  await expect(fact(page, 'Name')).toHaveText('Sales Orders')
  await expect(fact(page, 'Singular name')).toHaveText(/^Sales Order\s*What one of its members is called\.$/)
  await expect(page.getByRole('heading', { level: 4, name: 'What it is' })).toBeVisible()
  await expect(page.locator('.markdown strong')).toHaveText('customer')
  await expect(lists(page).getByRole('link', { name: 'sales-order', exact: true })).toBeVisible()

  // Why it was registered is in its history, with who did it.
  await page.getByRole('link', { name: 'History' }).click()
  await expect(page).toHaveTitle('sales-order · History · Ontology · AbcDw')
  const entry = page.locator('details.revision')
  await expect(entry).toHaveCount(1)
  await expect(entry.getByText('Agreed with sales')).toBeVisible()
  await expect(entry.locator(':scope > summary')).toContainText('test_user_no_auth')
})

test('documentation is shown as a page, and nothing in it becomes part of the application', async ({ page, request }) => {
  await register(
    request,
    population('customer', 'Customers', 'Customer', {
      documentation: [
        '# Customer',
        '',
        'A party that <b>bought</b> something. <script>window.reached = true</script>',
        '',
        '<img src="x" onerror="window.reached = true">',
        '',
        '| Sign | Counts |',
        '| --- | --- |',
        '| A signed order | yes |',
        '',
        '- [x] agreed with sales',
        '',
        'See [the handbook](https://example.com/handbook), [the list](/ontology), and [this](javascript:window.reached=true).',
      ].join('\n'),
    }),
  )
  await page.goto('/ontology/objects/customer')

  // Markdown is shown as what it stands for.
  const shown = page.locator('.markdown')
  await expect(shown.getByRole('heading', { level: 4, name: 'Customer' })).toBeVisible()
  await expect(shown.getByRole('table').getByRole('cell')).toHaveText(['A signed order', 'yes'])
  await expect(shown.getByRole('checkbox')).toBeChecked()

  // HTML is shown as it was typed, and runs nothing.
  await expect(shown).toContainText('A party that <b>bought</b> something.')
  await expect(shown.locator('b, script, img')).toHaveCount(0)
  expect(await page.evaluate(() => (window as unknown as { reached?: boolean }).reached)).toBeUndefined()

  // A link leads out beside the application or stays inside it, and to nothing that would run.
  await expect(shown.getByRole('link', { name: 'the handbook' })).toHaveAttribute('target', '_blank')
  await expect(shown.getByRole('link', { name: 'the handbook' })).toHaveAttribute('rel', 'noreferrer')
  await expect(shown.getByRole('link', { name: 'the list' })).toHaveAttribute('href', '/ontology')
  await expect(shown.locator('a[href^="javascript"]')).toHaveCount(0)
})

test('an ID that is not written as one is refused in the form, which offers one that is', async ({ page, request }) => {
  await register(request, population('customer', 'Customers', 'Customer'))
  await page.goto('/ontology/new/population')

  await page.getByLabel('Name', { exact: true }).fill('Sales Orders')
  await page.getByLabel('Singular name').fill('Sales Order')
  await page.getByLabel('ID', { exact: true }).fill('Sales_Order')

  await expect(page.getByText('That is not written as an ID.')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Register…' })).toBeDisabled()

  // Nothing is put right unasked: the form offers, and the one who types decides.
  await page.getByRole('button', { name: 'Use sales-order' }).click()
  await expect(page.getByLabel('ID', { exact: true })).toHaveValue('sales-order')
  await expect(page.getByRole('button', { name: 'Register…' })).toBeEnabled()

  // An ID names one object, whatever its kind.
  await page.getByLabel('ID', { exact: true }).fill('customer')
  await expect(page.getByText('already. An ID names one object, whatever its kind.')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Register…' })).toBeDisabled()
})

test('a subset is registered with its parent, and each then shows the other', async ({ page, request }) => {
  await register(request, population('party', 'Parties', 'Party'), population('prospect', 'Prospects', 'Prospect'))
  await page.goto('/ontology/new/population')

  await page.getByLabel('Name', { exact: true }).fill('Customers')
  await page.getByLabel('Singular name').fill('Customer')
  const parents = page.getByRole('combobox', { name: 'Subset of' })
  await parents.fill('par')
  await expect(page.getByRole('listbox').getByRole('option')).toHaveText(['partyParties'])
  await page.getByRole('listbox').getByRole('option', { name: 'party' }).click()
  await expect(page.getByRole('list', { name: 'Populations it is a subset of' }).getByRole('listitem')).toHaveText(['party'])

  // What is chosen is no longer offered, and can be taken out again.
  await parents.click()
  await expect(page.getByRole('listbox').getByRole('option')).toHaveText(['prospectProspects'])
  await parents.press('Enter')
  await page.getByRole('button', { name: 'Take out prospect' }).click()
  await expect(page.getByRole('list', { name: 'Populations it is a subset of' }).getByRole('listitem')).toHaveText(['party'])

  await page.getByRole('group', { name: 'Membership' }).getByRole('button', { name: 'Exact' }).click()
  await page.getByRole('button', { name: 'Register…' }).click()

  // An exact population with one parent and no rule is worth a second look, and can be registered all the same.
  const dialog = page.getByRole('dialog', { name: 'Register population customer' })
  await expect(dialog.getByText("so it has exactly the members of 'party'")).toBeVisible()
  await dialog.getByRole('button', { name: 'Register all the same' }).click()

  await expect(page.getByRole('heading', { level: 2, name: 'customer' })).toBeVisible()
  await expect(page.getByText('Worth a second look')).toBeVisible()
  const facts = page.locator('.facts')
  await expect(facts.getByRole('link', { name: 'party' })).toBeVisible()
  await expect(facts.getByText('The members are exactly the things')).toBeVisible()

  await facts.getByRole('link', { name: 'party' }).click()
  await expect(page.getByRole('heading', { level: 2, name: 'party' })).toBeVisible()
  await expect(page.locator('.part').filter({ hasText: 'Subsets' }).getByRole('link', { name: 'customer' })).toBeVisible()
})

test('a relation is registered by what it runs between, and its ID and its name follow', async ({ page, request }) => {
  await register(request, population('customer', 'Customers', 'Customer'), population('sales-order', 'Sales Orders', 'Sales Order'))
  await page.goto('/ontology')
  await lists(page).getByRole('link', { name: 'New relation' }).click()

  await page.getByRole('combobox', { name: 'Runs from' }).click()
  await page.getByRole('listbox').getByRole('option', { name: 'customer' }).click()
  await page.getByLabel('Says of it').fill('places')
  // The keyboard alone chooses as well: typing narrows the list, and Enter takes what is marked.
  await page.getByRole('combobox', { name: 'Runs to' }).fill('order')
  await page.getByRole('combobox', { name: 'Runs to' }).press('Enter')

  await expect(page.getByRole('combobox', { name: 'Runs to' })).toHaveValue('sales-order')
  await expect(page.getByText('customer--places--sales-order', { exact: true })).toBeVisible()
  // The name says what one member of each population is called, and not what the populations are called.
  await expect(page.getByLabel('Name', { exact: true })).toHaveValue('Customer places Sales Order')

  await page.getByRole('button', { name: 'Register…' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Register', exact: true }).click()

  await expect(page.getByRole('heading', { level: 2, name: 'customer--places--sales-order' })).toBeVisible()
  const facts = page.locator('.facts')
  await expect(facts.getByRole('link', { name: 'customer', exact: true })).toBeVisible()
  await expect(facts.getByRole('link', { name: 'sales-order', exact: true })).toBeVisible()
  await expect(facts.getByText('places', { exact: true })).toBeVisible()

  // The population it runs from lists it, and its form no longer lets what it runs between be changed.
  await facts.getByRole('link', { name: 'customer', exact: true }).click()
  await expect(
    page.locator('.part').filter({ hasText: 'Relations from it' }).getByRole('link', { name: 'customer--places--sales-order' }),
  ).toBeVisible()
  await page.goto('/ontology/objects/customer--places--sales-order/change')
  await expect(page.getByRole('combobox', { name: 'Runs from' })).toBeDisabled()
  await expect(page.getByLabel('Says of it')).toBeDisabled()
  await expect(page.getByRole('combobox', { name: 'Runs to' })).toBeDisabled()
})

test('a rule is added from the page of what it is about', async ({ page, request }) => {
  await register(
    request,
    population('customer', 'Customers', 'Customer'),
    population('sales-order', 'Sales Orders', 'Sales Order'),
    population('product', 'Products', 'Product'),
  )
  await page.goto('/ontology/objects/customer')

  await expect(page.getByText('No rule is about it.')).toBeVisible()
  await page.getByRole('link', { name: 'Add a rule' }).click()

  await expect(page.getByRole('heading', { level: 2, name: 'New rule' })).toBeVisible()
  await expect(page.getByRole('combobox', { name: 'About' })).toHaveValue('customer')
  await page.getByLabel('Name', { exact: true }).fill('Customer has ordered')
  await expect(page.getByLabel('ID', { exact: true })).toHaveValue('customer-has-ordered')
  await page.getByLabel('Statement').fill('A customer has placed at least one sales order.')
  await page.getByRole('combobox', { name: 'Refers to' }).fill('sales')
  await page.getByRole('listbox').getByRole('option', { name: 'sales-order' }).click()
  // What the rule is about is not something it also refers to, so it is not offered.
  await page.getByRole('combobox', { name: 'Refers to' }).fill('customer')
  await expect(page.getByRole('listbox')).toContainText('No other object has that in its ID or its name.')
  await page.getByRole('combobox', { name: 'Refers to' }).press('Escape')

  await page.getByRole('button', { name: 'Register…' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Register', exact: true }).click()

  // The rule says what it states, and that it is a membership rule, since it is about a population.
  await expect(page.getByRole('heading', { level: 2, name: 'customer-has-ordered' })).toBeVisible()
  await expect(page.locator('.statement.leading')).toHaveText('A customer has placed at least one sales order.')
  await expect(page.locator('.detail-title').getByText('Membership rule')).toBeVisible()
  await expect(page.locator('.facts').getByRole('link', { name: 'sales-order' })).toBeVisible()

  // The population lists the rule with its statement, though nothing of the population was changed.
  await page.locator('.facts').getByRole('link', { name: 'customer', exact: true }).click()
  const rules = page.locator('.part').filter({ hasText: 'Rules' })
  await expect(rules.getByRole('link', { name: 'customer-has-ordered' })).toBeVisible()
  await expect(rules.getByText('A customer has placed at least one sales order.')).toBeVisible()
  await expect(page.getByText('Customers · revision 1 · registered')).toBeVisible()

  // What was done to its rules is among its own history.
  await page.getByRole('link', { name: 'History' }).click()
  const entries = page.locator('details.revision')
  await expect(entries).toHaveCount(2)
  await expect(entries.nth(0).locator(':scope > summary')).toContainText(/Registered\s*rule customer-has-ordered\s*Revision 1 of the rule/)
  await expect(entries.nth(1).locator(':scope > summary')).toContainText(/Registered\s*Revision 1\s*Current/)
  await expect(entries.nth(0).getByRole('link', { name: 'customer-has-ordered' })).toBeVisible()
})

test('a change is the next revision, and the history sets it against what was said before', async ({ page, request }) => {
  await register(
    request,
    population('party', 'Parties', 'Party'),
    population('customer', 'Customers', 'Customer', { subsetOf: ['party'], tags: ['core'], documentation: 'A party that bought something.' }),
  )
  await page.goto('/ontology/objects/customer')
  await page.getByRole('link', { name: 'Change', exact: true }).click()

  // A form that says what is registered already has nothing to change.
  await expect(page.getByRole('heading', { level: 2, name: 'Change customer' })).toBeVisible()
  await expect(page.getByLabel('ID', { exact: true })).toBeDisabled()
  await expect(page.getByText('Nothing is changed yet.')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Change…' })).toBeDisabled()

  await page.getByLabel('Name', { exact: true }).fill('Clients')
  await page.getByLabel('Singular name').fill('Client')
  await documentation(page).fill('A party that bought something, or agreed to.')
  await page.getByRole('button', { name: 'Take out party' }).click()
  await page.getByLabel('Tags', { exact: true }).fill('crm')
  await page.getByLabel('Tags', { exact: true }).press('Enter')
  await page.getByLabel('Why').fill('Renamed with sales')
  await page.getByRole('button', { name: 'Change…' }).click()
  await page.getByRole('dialog', { name: 'Change population customer' }).getByRole('button', { name: 'Change', exact: true }).click()

  await expect(page.getByText('Clients · revision 2 · last changed')).toBeVisible()
  await expect(fact(page, 'Singular name')).toContainText('Client')
  await expect(page.locator('.facts').getByText('No other population')).toBeVisible()
  await expect(page.locator('.facts').getByText('core, crm')).toBeVisible()

  await page.getByRole('link', { name: 'History' }).click()
  const entries = page.locator('details.revision')
  await expect(entries).toHaveCount(2)
  const changed = entries.nth(0)
  await expect(changed.locator(':scope > summary')).toContainText(
    /Changed\s*the name, the singular name, what it is a subset of, the tags, and the documentation\s*Revision 2\s*Current/,
  )
  await expect(changed.getByText('Renamed with sales')).toBeVisible()
  await expect(changed.locator('.values .old')).toHaveText(['Customers', 'Customer'])
  await expect(changed.locator('.values del a')).toHaveText('party')
  await expect(changed.locator('.values ins')).toHaveText('crm')
  await expect(changed.locator('pre.text-diff ins')).toHaveText('something, or agreed to.')
  await expect(changed.locator('pre.text-diff del')).toHaveText('something.')

  // The text can also be read as it is, and every entry holds the whole definition as a document.
  await changed.getByLabel('Compare with revision 1').uncheck()
  await expect(changed.locator('pre.written-text')).toHaveText('A party that bought something, or agreed to.')
  await changed.getByText('Show the document').click()
  await expect(changed.locator('details.sql pre')).toContainText('"name": "Clients"')
  await expect(changed.locator('details.sql pre')).toContainText('"singularName": "Client"')

  // The first entry is told whole.
  await entries.nth(1).locator(':scope > summary').click()
  await expect(entries.nth(1).locator('pre.written-text')).toHaveText('A party that bought something.')
  await expect(entries.nth(1).getByRole('link', { name: 'party' })).toBeVisible()
})

test('the form for a change says what the change reaches', async ({ page, request }) => {
  await registerSales(request)
  const reached: { id: string }[] = await (await request.get('/api/ontology/objects/party/impact')).json()
  await page.goto('/ontology/objects/party/change')

  // What rests on a party, directly or through others: its subsets first, then what rests on those.
  const reach = page.locator('details.section').filter({ hasText: 'A change to it reaches' })
  await expect(reach.getByRole('heading', { level: 3 })).toHaveText(`A change to it reaches ${reached.length} other objects`)
  await expect(reach.locator('.object-links')).toBeHidden()
  await reach.locator(':scope > summary').click()
  await expect(reach.locator('.object-links > li a')).toHaveText(reached.map((each) => each.id))
  expect(reached.slice(0, 2).map((each) => each.id)).toEqual(['customer', 'supplier'])
  expect(reached.map((each) => each.id)).toContain('key-account')

  // An object nothing rests on says nothing of it, once the answer that nothing does is there.
  const answered = page.waitForResponse((response) => response.url().endsWith('/api/ontology/objects/supplier/impact'))
  await page.goto('/ontology/objects/supplier/change')
  expect(await (await answered).json()).toEqual([])
  await expect(page.getByRole('heading', { level: 2, name: 'Change supplier' })).toBeVisible()
  await expect(page.getByText('A change to it reaches')).toHaveCount(0)
})

test('a change made from a revision that is no longer the latest is refused', async ({ page, request }) => {
  await register(request, population('customer', 'Customers', 'Customer'))
  await page.goto('/ontology/objects/customer/change')
  await page.getByLabel('Name', { exact: true }).fill('Clients')

  // Someone else changes it while the form is open.
  const elsewhere = await request.put('/api/ontology/objects/customer', {
    data: { ...population('customer', 'Buyers', 'Buyer'), fromRevision: 1 },
  })
  expect(elsewhere.status()).toBe(200)

  await page.getByRole('button', { name: 'Change…' }).click()
  const dialog = page.getByRole('dialog', { name: 'Change population customer' })
  await expect(dialog.getByText("Population 'customer' was changed since revision 1: it is at revision 2 now")).toBeVisible()
  await expect(dialog.getByRole('button', { name: 'Change', exact: true })).toBeDisabled()
  expect((await (await request.get('/api/ontology/objects/customer')).json()).definition.name).toBe('Buyers')

  // Back in the form, what was typed is still there, and the form says what happened.
  await dialog.getByRole('button', { name: 'Cancel' }).click()
  await expect(page.getByText('It was changed while this form was open.')).toBeVisible()
  await expect(page.getByText('The form was opened on revision 1, and the population is at revision 2 now')).toBeVisible()
  await expect(page.getByLabel('Name', { exact: true })).toHaveValue('Clients')
})

test('an object that others name is not removed, and the dialog leads to what names it', async ({ page, request }) => {
  await registerSales(request)
  await page.goto('/ontology/objects/customer')
  await page.getByRole('button', { name: 'Remove' }).click()

  const dialog = page.getByRole('dialog', { name: 'Remove population customer' })
  await expect(dialog.getByText('The population cannot be removed while other definitions name it.')).toBeVisible()
  await expect(dialog.locator('.in-the-way li')).toHaveText([
    /^customer--places--sales-order\s*Customer places Sales Order\s*runs from it$/,
    /^customer-has-ordered\s*Customer has ordered\s*is about it$/,
    /^key-account\s*Key Accounts\s*is a subset of it$/,
    /^order-has-one-customer\s*Order has one customer\s*refers to it$/,
  ])
  // There is nothing to confirm: the dialog offers no removal.
  await expect(dialog.getByRole('button', { name: 'Remove population' })).toHaveCount(0)
  await expect(dialog.locator('.dialog-footer').getByRole('button')).toHaveText(['Close'])

  await dialog.getByRole('link', { name: 'key-account' }).click()

  await expect(page.getByRole('heading', { level: 2, name: 'key-account' })).toBeVisible()
  await expect(page.getByRole('dialog')).toHaveCount(0)
})

test('an object that nothing names is removed, keeps its page, and is registered again', async ({ page, request }) => {
  await register(request, population('party', 'Parties', 'Party'), population('supplier', 'Suppliers', 'Supplier', { subsetOf: ['party'] }))
  await page.goto('/ontology/objects/supplier')
  await page.getByRole('button', { name: 'Remove' }).click()

  const dialog = page.getByRole('dialog', { name: 'Remove population supplier' })
  await dialog.getByLabel('Why').fill('Not needed yet')
  await dialog.getByRole('button', { name: 'Remove population' }).click()

  // Its ID stays its own, so its page stays, and says that it was removed.
  await expect(page.getByText('This population was removed')).toBeVisible()
  await expect(page.locator('.detail-title').getByText('Removed')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Remove' })).toHaveCount(0)
  await expect(lists(page).getByRole('link', { name: 'supplier' })).toHaveCount(0)
  await lists(page).getByLabel('Show what was removed').check()
  await expect(lists(page).getByRole('link', { name: 'supplier Removed' })).toBeVisible()

  // It comes back under its ID, starting from what it said when it went.
  await page.getByRole('link', { name: 'Register again' }).click()
  await expect(page.getByRole('heading', { level: 2, name: 'Register supplier again' })).toBeVisible()
  await expect(page.getByLabel('ID', { exact: true })).toHaveValue('supplier')
  await expect(page.getByLabel('ID', { exact: true })).toBeDisabled()
  await expect(page.getByLabel('Name', { exact: true })).toHaveValue('Suppliers')
  await expect(page.getByLabel('Singular name')).toHaveValue('Supplier')
  await expect(page.getByRole('list', { name: 'Populations it is a subset of' }).getByRole('listitem')).toHaveText(['party'])
  await page.getByRole('button', { name: 'Register…' }).click()
  await page.getByRole('dialog', { name: 'Register population supplier' }).getByRole('button', { name: 'Register', exact: true }).click()

  await expect(page.getByText('Suppliers · revision 3 · last changed')).toBeVisible()
  await expect(page.locator('.detail-title').getByText('Removed')).toHaveCount(0)
  await page.getByRole('link', { name: 'History' }).click()
  const entries = page.locator('details.revision')
  await expect(entries.locator('summary .badge:first-child')).toHaveText(['Registered again', 'Removed', 'Registered'])
  await entries.nth(1).locator(':scope > summary').click()
  await expect(entries.nth(1).getByText('Not needed yet')).toBeVisible()
})

test('an address that names no object, or a kind there is not, says so', async ({ page, request }) => {
  await register(
    request,
    population('customer', 'Customers', 'Customer'),
    population('order', 'Orders', 'Order'),
    relation('customer', 'places', 'order', 'Places'),
  )
  await register(request, rule('order-is-placed', 'Order is placed', 'customer--places--order', 'Every order is placed by a customer.'))

  await page.goto('/ontology/objects/supplier')
  await expect(page.getByRole('heading', { level: 2, name: 'There is no such object' })).toBeVisible()

  await page.goto('/ontology/new/entity')
  await expect(page.getByRole('heading', { level: 2, name: 'There is no such kind of object' })).toBeVisible()

  // A rule about a relation is a relation constraint, and what a rule is about is fixed.
  await page.goto('/ontology/objects/order-is-placed')
  await expect(page.locator('.detail-title').getByText('Relation constraint')).toBeVisible()
  await page.getByRole('link', { name: 'Change', exact: true }).click()
  await expect(page.getByRole('combobox', { name: 'About' })).toBeDisabled()
  await expect(page.getByRole('combobox', { name: 'About' })).toHaveValue('customer--places--order')
})
