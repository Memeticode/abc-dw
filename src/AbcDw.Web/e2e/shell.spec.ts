import { expect, test } from './support/app.ts'

// The shell of the application: that the host serves the front end over a database that is
// set up, that the features are there to go to, and that each opens.

test('the application opens on reference data and lists its features', async ({ page }) => {
  await page.goto('/')

  await expect(page).toHaveURL(/\/reference-data$/)
  const features = page.getByRole('navigation', { name: 'Features' })
  await expect(features.getByRole('link')).toHaveText([
    'Administration',
    'Reference Data',
    'Data Sources',
    'Data Transformation',
    'Ontology',
  ])
  await expect(features.getByText('test_user_no_auth')).toBeVisible()
})

test('every feature opens its own page', async ({ page }) => {
  await page.goto('/')
  const features = page.getByRole('navigation', { name: 'Features' })

  for (const feature of ['Administration', 'Reference Data', 'Data Sources', 'Data Transformation', 'Ontology']) {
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
  const ontology = await (await request.get('/api/ontology')).json()

  expect(state.answers).toBe(true)
  expect(state.missingSchemas).toEqual([])
  expect(state.missingTables).toEqual([])
  expect(ontology).toEqual({ changeNumber: 0, populations: 0, relations: 0, rules: 0, domains: 0, tags: 0 })

  await page.goto('/reference-data')
  await expect(page.getByRole('heading', { level: 1, name: 'Reference Data' })).toBeVisible()
})

test('what one test registers is not there for another', async ({ request }) => {
  const registered = await request.post('/api/ontology/objects', {
    data: { kind: 'Population', id: 'customer', name: 'Customers', singularName: 'Customer' },
  })
  expect(registered.status()).toBe(201)

  // Two tests register the same population, each in a database of its own.
  expect((await (await request.get('/api/ontology')).json()).populations).toBe(1)
})

test('and the same population can be registered again by the next', async ({ request }) => {
  const registered = await request.post('/api/ontology/objects', {
    data: { kind: 'Population', id: 'customer', name: 'Customers', singularName: 'Customer' },
  })

  expect(registered.status()).toBe(201)
})
