import { expect, test } from './support/app.ts'

// What the Administration page says of the database's own login, as which every piece of
// SQL a user writes is run.

test('the database card warns when AbcDw is signed in as a superuser of the database server', async ({ page, request }) => {
  // The tests are signed in as the login the server was made with, which is a superuser.
  const state = await (await request.get('/api/administration/database/state')).json()
  expect(state).toMatchObject({ login: 'postgres', loginIsSuperuser: true })

  await page.goto('/administration')
  const card = page.locator('.database-card', { hasText: 'ConnectionStrings:AbcDw' })
  const warning = card.getByRole('alert')

  await expect(warning).toContainText('AbcDw is signed in as postgres, which is a superuser of the database server.')
  await expect(warning).toContainText('reading files on the database server')
  await expect(warning).toContainText('Give AbcDw a login of its own that is no superuser')
})
