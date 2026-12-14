import type { Locator, Page } from '@playwright/test'
import { expect, test } from './support/app.ts'
import { change, population, register, registerSales } from './support/ontology.ts'

// Finding things in the ontology: the search over everything that is said, the choices that
// narrow the lists to a knowledge domain or a tag, and the knowledge domains themselves.

/** The lists on the left of the feature. */
const lists = (page: Page) => page.getByRole('complementary', { name: 'Ontology' })

/** The part of the lists under one heading: Populations, Relations, or Rules. */
const part = (page: Page, heading: string) =>
  lists(page)
    .locator('section')
    .filter({ has: page.getByRole('button', { name: new RegExp(`^${heading}`) }) })

/** The IDs listed under a heading. */
const listed = (page: Page, heading: string): Locator => part(page, heading).locator('.pane-list .mono')

test('a search finds objects by words wherever they are said, and says where it found them', async ({ page, request }) => {
  await registerSales(request)
  await register(request, population('sku', 'Stock Keeping Units', 'Stock Keeping Unit'), population('staff', 'Staff', 'Staff Member'))
  await page.goto('/ontology')
  const search = lists(page).getByRole('searchbox', { name: 'Search the ontology' })
  await expect(listed(page, 'Populations')).toHaveCount(9)

  // In the IDs, of every kind at once. Each heading says how many it found.
  await search.fill('order')
  await expect(listed(page, 'Populations')).toHaveText(['sales-order'])
  await expect(listed(page, 'Relations')).toHaveText(['customer--places--sales-order', 'sales-order--contains--product'])
  await expect(listed(page, 'Rules')).toHaveText(['customer-has-ordered', 'large-order-is-approved', 'order-has-one-customer'])
  await expect(part(page, 'Populations').getByRole('button', { name: /^Populations\s*1$/ })).toBeVisible()
  await expect(lists(page).locator('.item-found')).toHaveCount(0)

  // In what a rule states, with the words around what was found, whatever their capitals.
  await search.fill('APPROVAL limit')
  await expect(listed(page, 'Rules')).toHaveText(['large-order-is-approved'])
  await expect(part(page, 'Rules').locator('.item-found')).toContainText('above the approval limit')
  await expect(part(page, 'Populations').getByText('No population was found.')).toBeVisible()
  await expect(part(page, 'Relations').getByText('No relation was found.')).toBeVisible()

  // In the documentation.
  await search.fill('legal name')
  await expect(listed(page, 'Populations')).toHaveText(['party'])
  await expect(part(page, 'Populations').locator('.item-found')).toContainText('legal name')

  // In a name that its ID does not show.
  await search.fill('stock keeping')
  await expect(listed(page, 'Populations')).toHaveText(['sku'])
  await expect(part(page, 'Populations').locator('.item-found')).toHaveText('Stock Keeping Units')

  // In what one member of a population is called, which its own name, in the plural, need not say.
  await search.fill('member')
  await expect(listed(page, 'Populations')).toHaveText(['staff'])
  await expect(part(page, 'Populations').locator('.item-found')).toHaveText('Staff Member')

  // In a tag, and in what a knowledge domain is called.
  await search.fill('core')
  await expect(listed(page, 'Populations')).toHaveText(['customer', 'party'])
  await expect(part(page, 'Populations').locator('.item-found')).toHaveText(['In its tags', 'In its tags'])
  await search.fill('master data')
  await expect(listed(page, 'Populations')).toHaveText(['customer', 'party', 'product', 'supplier'])
  await expect(part(page, 'Populations').locator('.item-found').first()).toHaveText('In its knowledge domains')

  // What was found leads to it, and the way back is to everything.
  await listed(page, 'Populations').filter({ hasText: 'product' }).click()
  await expect(page.getByRole('heading', { level: 2, name: 'product' })).toBeVisible()
  await lists(page).getByRole('button', { name: 'Show everything' }).click()
  await expect(search).toHaveValue('')
  await expect(listed(page, 'Populations')).toHaveCount(9)
})

test('the lists are narrowed to a knowledge domain and to a tag', async ({ page, request }) => {
  await registerSales(request)
  await page.goto('/ontology')
  const domain = lists(page).getByLabel('Show only what is filed under one knowledge domain')
  const tag = lists(page).getByLabel('Show only what has one tag')

  // Each choice says how many objects it would leave.
  await expect(domain.getByRole('option')).toHaveText(['Any knowledge domain', 'Master Data (4)', 'Sales (7)'])
  await expect(tag.getByRole('option')).toHaveText(['Any tag', 'approval (1)', 'core (2)'])

  await domain.selectOption('sales')
  await expect(listed(page, 'Populations')).toHaveText(['customer', 'key-account', 'sales-order'])
  await expect(listed(page, 'Relations')).toHaveText(['customer--places--sales-order', 'sales-order--contains--product'])
  await expect(listed(page, 'Rules')).toHaveText(['customer-has-ordered', 'order-has-one-customer'])

  // Both narrow together, and with what is searched for.
  await tag.selectOption('core')
  await expect(listed(page, 'Populations')).toHaveText(['customer'])
  await expect(part(page, 'Rules').getByText('No rule was found.')).toBeVisible()
  await domain.selectOption('master-data')
  await expect(listed(page, 'Populations')).toHaveText(['customer', 'party'])
  await lists(page).getByRole('searchbox', { name: 'Search the ontology' }).fill('legal')
  await expect(listed(page, 'Populations')).toHaveText(['party'])

  await lists(page).getByRole('button', { name: 'Show everything' }).click()
  await expect(domain).toHaveValue('')
  await expect(tag).toHaveValue('')
  await expect(listed(page, 'Populations')).toHaveCount(7)

  // The knowledge domain an object is filed under is also the way to what else is.
  await listed(page, 'Populations').filter({ hasText: 'key-account' }).click()
  await page.locator('.facts').getByRole('button', { name: 'Sales' }).click()
  await expect(domain).toHaveValue('sales')
  await expect(listed(page, 'Populations')).toHaveText(['customer', 'key-account', 'sales-order'])
})

test('a knowledge domain is added, filed under, changed, and removed once nothing is filed under it', async ({ page, request }) => {
  await register(request, population('customer', 'Customers', 'Customer'), population('product', 'Products', 'Product'))
  await page.goto('/ontology')
  await lists(page).getByRole('link', { name: 'Knowledge Domains' }).click()

  await expect(page).toHaveTitle('Knowledge Domains · Ontology · AbcDw')
  await expect(page.getByRole('heading', { level: 2, name: 'There are no knowledge domains yet' })).toBeVisible()

  // Its ID follows its name until one is typed.
  await page.getByRole('button', { name: 'New domain' }).click()
  const adding = page.getByRole('dialog', { name: 'New knowledge domain' })
  await adding.getByLabel('Name', { exact: true }).fill('Master Data')
  await expect(adding.getByLabel('ID', { exact: true })).toHaveValue('master-data')
  await adding.getByLabel('Description').fill('What every other subject refers to.')
  await adding.getByRole('button', { name: 'Add domain' }).click()

  const row = page.getByRole('row').filter({ hasText: 'master-data' })
  await expect(row.getByRole('cell')).toHaveText(['master-data', 'Master Data', 'What every other subject refers to.', '0', ''])

  // An object is filed under it in its form.
  await page.goto('/ontology/objects/customer/change')
  await page.getByRole('combobox', { name: 'Knowledge domains' }).click()
  await page.getByRole('listbox').getByRole('option', { name: 'master-data' }).click()
  await page.getByRole('button', { name: 'Change…' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Change', exact: true }).click()
  await expect(page.locator('.facts').getByRole('button', { name: 'Master Data' })).toBeVisible()

  // How many are filed under it is the way to them.
  await lists(page).getByRole('link', { name: 'Knowledge Domains' }).click()
  await row.getByRole('button', { name: 'Show the 1 filed under master-data' }).click()
  await expect(lists(page).getByLabel('Show only what is filed under one knowledge domain')).toHaveValue('master-data')
  await expect(listed(page, 'Populations')).toHaveText(['customer'])

  // What it is called can be changed, and its ID cannot.
  await row.getByRole('button', { name: 'Change master-data' }).click()
  const changing = page.getByRole('dialog', { name: 'Change knowledge domain master-data' })
  await expect(changing.getByLabel('ID', { exact: true })).toBeDisabled()
  await changing.getByLabel('Name', { exact: true }).fill('Shared Data')
  await changing.getByRole('button', { name: 'Change domain' }).click()
  await expect(row.getByRole('cell').nth(1)).toHaveText('Shared Data')
  await expect(lists(page).getByLabel('Show only what is filed under one knowledge domain').getByRole('option', { name: 'Shared Data (1)' })).toBeAttached()

  // It stays while something is filed under it.
  await row.getByRole('button', { name: 'Remove master-data' }).click()
  const removing = page.getByRole('dialog', { name: 'Remove knowledge domain master-data' })
  await expect(removing.getByText("cannot be removed because 1 object is filed under it: 'customer'")).toBeVisible()
  await expect(removing.getByRole('button', { name: 'Remove domain' })).toBeDisabled()
  await removing.getByRole('button', { name: 'Cancel' }).click()

  await change(request, population('customer', 'Customers', 'Customer'))
  await page.goto('/ontology/domains')
  await row.getByRole('button', { name: 'Remove master-data' }).click()
  await removing.getByRole('button', { name: 'Remove domain' }).click()
  await expect(page.getByRole('heading', { level: 2, name: 'There are no knowledge domains yet' })).toBeVisible()
})
