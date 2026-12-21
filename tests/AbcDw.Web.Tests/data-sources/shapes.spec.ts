import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// Shapes: columns of the kinds Geography and Geometry, which a PostgreSQL database holds with
// the extension PostGIS. A dataset shows each as a shape is written, whatever the table keeps
// it as, and rows are neither sorted nor compared by one.

test('a dataset shows its shapes as they are written and does not offer to sort by them', async ({ app, page, request }) => {
  sql(
    readEnvironment(),
    `CREATE EXTENSION postgis;
     CREATE SCHEMA landed;
     CREATE TABLE landed.stores (store_id integer PRIMARY KEY, position point, area geography);
     INSERT INTO landed.stores VALUES
       (1, point(-122.33, 47.61), 'POLYGON((4 51,5 51,5 52,4 52,4 51))'),
       (2, NULL, NULL);`,
    app.database,
  )
  expect((await request.post('/api/data-sources', { data: { id: 'erp' } })).status()).toBe(201)

  // The table as it is before it is registered: a point of PostgreSQL's own is a flat shape.
  await page.goto('/data-sources/sources/erp/relations/landed/stores')
  await expect(page.getByRole('row', { name: /position/ })).toContainText('Geometry')
  await expect(page.getByRole('row', { name: /area/ })).toContainText('Geography')

  const registered = await request.post('/api/data-sources/erp/datasets', {
    data: { id: 'stores', backingRelation: { schema: 'landed', name: 'stores' }, columns: ['store_id', 'position', 'area'] },
  })
  expect(registered.status()).toBe(201)

  await page.goto('/data-sources/sources/erp/datasets/stores?tab=rows')
  await expect(page.getByRole('cell', { name: 'POINT (-122.33 47.61)' })).toBeVisible()
  await expect(page.getByRole('cell', { name: 'POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))' })).toBeVisible()
  await expect(page.getByRole('button', { name: /^store_id/ })).toBeEnabled()
  await expect(page.getByRole('button', { name: /^position/ })).toBeDisabled()
  await expect(page.getByRole('button', { name: /^area/ })).toBeDisabled()
})

test('a point is registered as a place on the earth, with its latitude first, and is shown there', async ({ app, page, request }) => {
  sql(
    readEnvironment(),
    `CREATE EXTENSION postgis;
     CREATE SCHEMA landed;
     CREATE TABLE landed.stores (store_id integer PRIMARY KEY, name varchar(60), position point);
     INSERT INTO landed.stores VALUES (1, 'Rotterdam', point(51.9225, 4.47917));`,
    app.database,
  )
  expect((await request.post('/api/data-sources', { data: { id: 'erp' } })).status()).toBe(201)
  await page.goto('/data-sources/sources/erp')

  // The form offers the ways a column can be read where there is more than one, and says why.
  await page.getByRole('button', { name: 'Register dataset' }).click()
  const registering = page.getByRole('dialog', { name: 'Register a dataset of erp' })
  await registering.getByLabel('Table or view').selectOption('landed.stores')
  const reading = registering.getByLabel('How the column position is read')
  await expect(reading).toHaveValue('')
  await expect(reading.locator('option')).toHaveText([
    'Geometry: a flat shape',
    'Geography: a place on the earth, longitude first',
    'Geography: a place on the earth, latitude first',
  ])
  await expect(registering.getByLabel('How the column name is read')).toHaveCount(0)
  await expect(registering.getByText('It is read as a flat shape unless it is said here to be a place on the earth')).toBeVisible()
  await reading.selectOption('OnTheEarthLatitudeFirst')
  await registering.getByRole('button', { name: 'Review' }).click()
  await page.getByRole('dialog', { name: 'Register dataset stores' }).getByRole('button', { name: 'Register dataset' }).click()
  await expect(page.locator('.detail-body table').getByRole('link', { name: 'stores', exact: true })).toBeVisible()

  // The dataset says how it reads the column, and shows the place with its longitude first.
  await page.goto('/data-sources/sources/erp/datasets/stores')
  await expect(page.getByRole('row', { name: /position/ })).toContainText(
    'Geography, read as a place on the earth, latitude first',
  )
  await page.getByRole('navigation', { name: 'Views of the dataset' }).getByRole('link', { name: 'Rows' }).click()
  await expect(page.getByRole('cell', { name: 'POINT (4.47917 51.9225)' })).toBeVisible()
})
