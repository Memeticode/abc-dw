import type { APIRequestContext } from '@playwright/test'
import { expect, test } from '../support/app.ts'

// The shell of the application: that the host serves the front end over a database that is
// set up, that the features are there to go to, and that each opens.

/** Registers a reference of currencies, keyed on a short code, through the API. */
const registerCurrencies = (request: APIRequestContext) =>
  request.post('/api/references', {
    data: {
      id: 'currency',
      columns: [
        { name: 'code', dataKind: 'String', isNullable: false, maxLength: 3 },
        { name: 'name', dataKind: 'String' },
      ],
      keyColumns: ['code'],
    },
  })

test('the application opens on reference data and lists its features', async ({ page }) => {
  await page.goto('/')

  await expect(page).toHaveURL(/\/reference-data$/)
  const features = page.getByRole('navigation', { name: 'Features' })
  await expect(features.getByRole('link')).toHaveText([
    'Administration',
    'Reference Data',
    'Data Sources',
    'Data Transformation',
    'Semantic Layer',
    'Reports',
  ])
  await expect(features.getByText('e2e_admin')).toBeVisible()
})

test('every feature opens its own page', async ({ page }) => {
  await page.goto('/')
  const features = page.getByRole('navigation', { name: 'Features' })

  for (const feature of ['Administration', 'Reference Data', 'Data Sources', 'Data Transformation', 'Semantic Layer', 'Reports']) {
    await features.getByRole('link', { name: feature, exact: true }).click()

    await expect(page.getByRole('heading', { level: 1, name: feature })).toBeVisible()
    await expect(page).toHaveTitle(new RegExp(`${feature} · AbcDw$`))
    // What the page asked the server has been answered by then, so that nothing says so is not for want of an answer.
    await page.waitForLoadState('networkidle')
    await expect(page.getByText('The database is not set up')).toHaveCount(0)
  }
})

test('the database a test starts with is set up and holds nothing', async ({ page, request }) => {
  const state = await (await request.get('/api/administration/database/state')).json()
  const references = await (await request.get('/api/references')).json()

  expect(state.answers).toBe(true)
  expect(state.missingSchemas).toEqual([])
  expect(state.missingTables).toEqual([])
  expect(state.missingRoles).toEqual([])
  expect(references).toEqual([])

  await page.goto('/reference-data')
  await expect(page.getByRole('heading', { level: 1, name: 'Reference Data' })).toBeVisible()
})

test('what one test registers is not there for another', async ({ request }) => {
  const registered = await registerCurrencies(request)
  expect(registered.status(), await registered.text()).toBe(201)

  // Two tests register the same reference, each in a database of its own.
  expect(await (await request.get('/api/references')).json()).toHaveLength(1)
})

test('and the same reference can be registered again by the next', async ({ request }) => {
  const registered = await registerCurrencies(request)

  expect(registered.status(), await registered.text()).toBe(201)
})
