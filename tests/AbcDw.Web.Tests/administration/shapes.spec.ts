import { expect, test } from '../support/app.ts'

// Whether the database holds shapes is said under Engine, where what it lacks for them is
// installed by a login that may. The login of these tests is the server's superuser, which may.

test('a database without PostGIS says so, and holds shapes once they are enabled', async ({ page, request }) => {
  await page.goto('/administration/engine')
  const shapes = page.getByRole('listitem').filter({ hasText: 'Shapes' })
  await expect(shapes).toContainText('The extension PostGIS is not installed in this database.')
  await expect(shapes.getByText('Not enabled')).toBeVisible()

  await shapes.getByRole('button', { name: 'Enable' }).click()
  const enabling = page.getByRole('dialog', { name: 'Enable shapes' })
  await expect(enabling).toContainText('Install what columns of shapes need')
  await enabling.getByRole('button', { name: 'Enable' }).click()

  await expect(shapes.getByText('Available', { exact: true })).toBeVisible()
  await expect(shapes).toContainText('Columns of the kinds Geography and Geometry can be held')
  await expect(shapes.getByRole('button', { name: 'Enable' })).toHaveCount(0)

  // A reference can then be given a column of shapes.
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
})
