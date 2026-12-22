import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// A reference with a column of shapes: the kinds are offered with the others, a shape is typed
// as its well-known text, and what is no shape is refused with how one is written.

test('a shape is typed into a row of a reference as text and shown as shapes are written', async ({ app, page, request }) => {
  sql(readEnvironment(), 'CREATE EXTENSION postgis', app.database)
  const created = await request.post('/api/references', {
    data: {
      id: 'places',
      columns: [
        { name: 'code', dataKind: 'String', isNullable: false, maxLength: 10 },
        { name: 'spot', dataKind: 'Geography', isNullable: true },
      ],
      keyColumns: ['code'],
    },
  })
  expect(created.status()).toBe(201)

  // A column of either kind of shape can be added, and neither is one to keep unique or order an index by.
  await page.goto('/reference-data/places')
  await page.getByRole('button', { name: 'Add a column' }).click()
  const adding = page.getByRole('dialog', { name: 'Add a column' })
  await expect(adding.getByLabel('Kind of value').locator('option')).toContainText(['Geography', 'Geometry'])
  await adding.getByRole('button', { name: 'Cancel' }).click()

  await page.goto('/reference-data/places?tab=rows')
  await page.getByRole('button', { name: 'Add row', exact: true }).click()
  const row = page.getByRole('dialog', { name: 'Add row' })
  await row.getByLabel(/^code/).fill('RTM')
  await expect(row.getByLabel(/^spot/)).toHaveAttribute('placeholder', 'POINT (4.47917 51.9225)')
  await row.getByLabel(/^spot/).fill('polygon((4 51,4 52,5 52,5 51,4 51))')
  await row.getByRole('button', { name: 'Add row' }).click()

  // It is shown as a shape is written, whatever way it was typed.
  await expect(page.getByRole('cell', { name: 'POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))' })).toBeVisible()

  await page.getByRole('button', { name: /^Edit the row .*RTM/ }).click()
  const editing = page.getByRole('dialog', { name: 'Edit row' })
  await expect(editing.getByLabel(/^spot/)).toHaveValue('POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))')
  await editing.getByLabel(/^spot/).fill('4.47917, 51.9225')
  await editing.getByRole('button', { name: 'Save changes' }).click()
  await expect(editing.getByText('written like POINT (4.47917 51.9225)')).toBeVisible()
})
