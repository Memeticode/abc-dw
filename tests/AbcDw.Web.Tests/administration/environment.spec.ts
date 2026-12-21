import type { Locator, Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// What the deployment calls itself: the name, the environment tag, and the color given under
// Environment on the Administration page, and the button at the top of the navigation and the
// title of the browser's tab, which show them.

/** The button at the top of the navigation, which names the deployment. */
const brand = (page: Page) => page.getByRole('navigation', { name: 'Features' }).locator('.brand')

/** The form under Environment. */
const form = (page: Page) => page.locator('.environment-card')

/** The picture of the button, in the form. */
const preview = (page: Page) => form(page).locator('.environment-preview-nav .brand')

/** The box a name is typed into. Its label is also part of the label of the box that shows the tag. */
const nameField = (page: Page) => form(page).getByRole('textbox', { name: 'Name' })

/** Whether what an element says is cut short because there is no room for all of it. */
const isCutShort = (element: Locator) => element.evaluate((each) => each.scrollWidth > each.clientWidth)

test('a deployment is given a name, a tag, and a color, which the navigation and the tab then show', async ({ page }) => {
  await page.goto('/administration/environment')

  // A deployment that was given nothing goes by the application's name.
  await expect(page.getByRole('region', { name: 'Environment', exact: true })).toBeVisible()
  await expect(brand(page)).toHaveText('AbcDw')
  await expect(brand(page)).not.toHaveClass(/marked/)
  await expect(page).toHaveTitle('Environment · Administration · AbcDw')
  await expect(form(page).getByRole('button', { name: 'Save' })).toBeDisabled()
  await expect(form(page).getByRole('radio', { name: 'None' })).toBeChecked()

  await nameField(page).fill('Marketing DW')
  await form(page).getByLabel('Environment tag').fill('staging')
  await form(page).getByRole('radio', { name: 'Orange' }).check()

  // The picture shows it before it is saved, and the navigation not until then.
  await expect(preview(page).locator('.brand-name')).toHaveText('Marketing DW')
  await expect(preview(page).locator('.brand-tag')).toHaveText('staging')
  await expect(preview(page)).toHaveClass(/env-orange/)
  await expect(brand(page)).toHaveText('AbcDw')

  await form(page).getByRole('button', { name: 'Save' }).click()

  await expect(brand(page).locator('.brand-name')).toHaveText('Marketing DW')
  await expect(brand(page).locator('.brand-tag')).toHaveText('staging')
  await expect(brand(page)).toHaveClass(/marked env-orange/)
  await expect(page).toHaveTitle('Environment · Administration · Marketing DW (staging)')
  await expect(form(page).getByText(/Last changed .* by e2e_admin/)).toBeVisible()
  await expect(form(page).getByRole('button', { name: 'Save' })).toBeDisabled()

  // A name and a tag of ordinary length are both there in full, the tag under the name.
  expect(await isCutShort(brand(page).locator('.brand-name'))).toBe(false)
  expect(await isCutShort(brand(page).locator('.brand-tag'))).toBe(false)
  const nameBox = await brand(page).locator('.brand-name').boundingBox()
  const tagBox = await brand(page).locator('.brand-tag').boundingBox()
  expect(tagBox!.y).toBeGreaterThanOrEqual(nameBox!.y + nameBox!.height)
  expect(tagBox!.x).toBe(nameBox!.x)

  // It is kept: another page, opened anew, says the same.
  await page.goto('/reference-data')
  await expect(brand(page).locator('.brand-name')).toHaveText('Marketing DW')
  await expect(brand(page).locator('.brand-tag')).toHaveText('staging')
  await expect(brand(page)).toHaveClass(/marked env-orange/)
  await expect(page).toHaveTitle('Reference Data · Marketing DW (staging)')

  // Collapsed, the button keeps its color, and pointing at it says the name and the tag.
  await brand(page).click()
  await expect(brand(page)).toHaveAttribute('aria-expanded', 'false')
  await expect(brand(page)).toHaveClass(/marked env-orange/)
  await expect(brand(page)).toHaveAttribute('title', 'Marketing DW · staging. Expand the navigation')
})

test('the tag can be kept without being shown, and everything can be taken away again', async ({ page, request }) => {
  const set = await request.put('/api/administration/environment', {
    data: { name: 'Marketing DW', tag: 'production', color: 'Red' },
  })
  expect(set.status(), await set.text()).toBe(200)
  await page.goto('/administration/environment')
  await expect(nameField(page)).toHaveValue('Marketing DW')
  await expect(form(page).getByLabel('Environment tag')).toHaveValue('production')
  await expect(form(page).getByRole('radio', { name: 'Red' })).toBeChecked()
  await expect(brand(page).locator('.brand-tag')).toHaveText('production')

  // The tag stays what it is, and is no longer shown: not on the button, and not in the tab.
  await form(page).getByLabel('Show the tag under the name').uncheck()
  await expect(preview(page).locator('.brand-tag')).toHaveCount(0)
  await form(page).getByRole('button', { name: 'Save' }).click()
  await expect(brand(page).locator('.brand-tag')).toHaveCount(0)
  await expect(brand(page)).toHaveClass(/marked env-red/)
  await expect(page).toHaveTitle('Environment · Administration · Marketing DW')
  await expect(form(page).getByLabel('Environment tag')).toHaveValue('production')
  expect(await (await request.get('/api/administration/environment')).json()).toMatchObject({
    name: 'Marketing DW',
    tag: 'production',
    color: 'Red',
    showsTag: false,
  })

  // What was typed and not saved is discarded, and the form says what is kept again.
  await nameField(page).fill('Something else')
  await form(page).getByRole('radio', { name: 'Teal' }).check()
  await form(page).getByRole('button', { name: 'Discard changes' }).click()
  await expect(nameField(page)).toHaveValue('Marketing DW')
  await expect(form(page).getByRole('radio', { name: 'Red' })).toBeChecked()
  await expect(brand(page).locator('.brand-name')).toHaveText('Marketing DW')

  // Emptied, each is taken away, and the deployment goes by the application's name again.
  await nameField(page).fill('')
  await form(page).getByLabel('Environment tag').fill('  ')
  await form(page).getByRole('radio', { name: 'None' }).check()
  await form(page).getByRole('button', { name: 'Save' }).click()
  await expect(brand(page)).toHaveText('AbcDw')
  await expect(brand(page)).not.toHaveClass(/marked/)
  await expect(page).toHaveTitle('Environment · Administration · AbcDw')
})

test('a name that is too long for the navigation is cut short there and said in full when pointed at', async ({ page, request }) => {
  const name = 'Enterprise Analytics and Reporting Data Warehouse'
  const set = await request.put('/api/administration/environment', { data: { name, tag: 'pre-production', color: 'Purple' } })
  expect(set.status(), await set.text()).toBe(200)
  await page.goto('/reference-data')

  await expect(brand(page).locator('.brand-name')).toHaveText(name)
  await expect(brand(page)).toHaveAttribute('title', `${name} · pre-production. Collapse the navigation`)

  // The name does not make the navigation wider: it is cut short, and the tag is still there in full.
  const nav = await page.getByRole('navigation', { name: 'Features' }).boundingBox()
  const button = await brand(page).boundingBox()
  const tag = await brand(page).locator('.brand-tag').boundingBox()
  expect(nav!.width).toBe(208)
  expect(button!.x + button!.width).toBeLessThanOrEqual(nav!.x + nav!.width)
  expect(tag!.x + tag!.width).toBeLessThanOrEqual(button!.x + button!.width)
  expect(await isCutShort(brand(page).locator('.brand-name'))).toBe(true)
  expect(await isCutShort(brand(page).locator('.brand-tag'))).toBe(false)
})

test('a database that was set up before the environment was kept says so, and has it once it is set up again', async ({
  app,
  page,
}) => {
  sql(readEnvironment(), 'DROP TABLE deployment_registry.environment', app.database)
  await page.goto('/administration/environment')

  // The shell goes by the application's name, and the section says what is missing and leads to where it is mended.
  await expect(brand(page)).toHaveText('AbcDw')
  const section = page.getByRole('region', { name: 'Environment', exact: true })
  await expect(section.getByText('The environment is kept in the database, which is not set up yet.')).toBeVisible()
  await expect(form(page)).toHaveCount(0)
  await section.getByRole('link', { name: 'Engine' }).click()
  await expect(page).toHaveURL(/\/administration\/engine$/)

  await page.getByRole('button', { name: 'Set up the database' }).click()
  await page.getByRole('dialog', { name: 'Set up the database' }).getByRole('button', { name: 'Set up the database' }).click()
  await page
    .getByRole('complementary', { name: 'Sections of Administration' })
    .getByRole('link', { name: 'Environment' })
    .click()

  await expect(nameField(page)).toBeVisible()
  await form(page).getByLabel('Environment tag').fill('dev')
  await form(page).getByRole('button', { name: 'Save' }).click()
  await expect(brand(page).locator('.brand-tag')).toHaveText('dev')
  await expect(page).toHaveTitle('Environment · Administration · AbcDw (dev)')
})
