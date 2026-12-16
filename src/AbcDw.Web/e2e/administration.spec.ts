import { expect, test } from './support/app.ts'

// What the Administration page says of the database's own login, and of the roles AbcDw
// keeps in the database, as one of which every piece of SQL a user writes is run.

test('the database card warns when AbcDw is signed in as a superuser of the database server', async ({ page, request }) => {
  // The tests are signed in as the login the server was made with, which is a superuser.
  const state = await (await request.get('/api/administration/database/state')).json()
  expect(state).toMatchObject({ login: 'postgres', loginIsSuperuser: true })

  await page.goto('/administration')
  const card = page.locator('.database-card', { hasText: 'ConnectionStrings:AbcDw' })
  const warning = card.getByRole('alert')

  await expect(warning).toContainText('AbcDw is signed in as postgres, which is a superuser of the database server.')
  await expect(warning).toContainText('runs as the role abcdw_engineer, not as this login')
  await expect(warning).toContainText('Give AbcDw a login of its own that is no superuser')
})

test('the database card lists the roles AbcDw keeps in the database, which setting it up made', async ({ page, request }) => {
  const database = await (await request.get('/api/administration/database')).json()
  expect(database.roles.map((role: { name: string }) => role.name)).toEqual([
    'abcdw_consumer',
    'abcdw_engineer',
    'abcdw_administrator',
  ])

  await page.goto('/administration')
  const roles = page.locator('.database-card').getByRole('region', { name: 'Roles' })
  await expect(roles.getByRole('listitem')).toHaveCount(3)
  for (const role of ['abcdw_consumer', 'abcdw_engineer', 'abcdw_administrator']) {
    const row = roles.getByRole('listitem').filter({ hasText: role })
    await expect(row).toContainText('Exists')
  }

  await expect(roles.getByRole('listitem').filter({ hasText: 'abcdw_engineer' })).toContainText(
    'The SQL of transformations and validations runs as it.',
  )
  await expect(page.getByText(/The database lacks/)).toHaveCount(0)
})
