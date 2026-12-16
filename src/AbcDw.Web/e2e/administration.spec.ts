import type { Page } from '@playwright/test'
import { expect, test } from './support/app.ts'

// The sections of the Administration page, in the list on the left, each of which opens beside
// it; and what the page says of the database's own login, and of the roles AbcDw keeps in the
// database, as one of which every piece of SQL a user writes is run.

const sections = (page: Page) => page.getByRole('complementary', { name: 'Sections of Administration' })

/** Each section as the list names it, and the last part of its address. */
const everySection = [
  ['Engine', 'engine'],
  ['Environment', 'environment'],
  ['Users', 'users'],
  ['Secrets', 'secrets'],
  ['Connections', 'connections'],
] as const

test('the sections are listed on the left, the first is open to begin with, and each opens beside the list', async ({ page }) => {
  await page.goto('/administration')

  await expect(sections(page).getByRole('link')).toHaveText(everySection.map(([name]) => name))
  await expect(page).toHaveURL(/\/administration\/engine$/)
  await expect(sections(page).getByRole('link', { name: 'Engine' })).toHaveAttribute('aria-current', 'page')

  for (const [name, address] of everySection) {
    await sections(page).getByRole('link', { name, exact: true }).click()

    // It is the one section beside the list, at an address of its own that the tab names.
    await expect(page).toHaveURL(new RegExp(`/administration/${address}$`))
    await expect(page.getByRole('region', { name, exact: true })).toBeVisible()
    await expect(page.locator('.split-main > section')).toHaveCount(1)
    await expect(sections(page).getByRole('link', { name, exact: true })).toHaveAttribute('aria-current', 'page')
    await expect(page).toHaveTitle(`${name} · Administration · AbcDw`)
  }

  // Opened at its address, a section is open again, and an address that is no section is no page.
  await page.goto('/administration/secrets')
  await expect(page.getByRole('region', { name: 'Secrets', exact: true })).toBeVisible()
  await page.goto('/administration/nothing-here')
  await expect(page.getByRole('heading', { name: 'There is no such page' })).toBeVisible()
})

test('the database card warns when AbcDw is signed in as a superuser of the database server', async ({ page, request }) => {
  // The tests are signed in as the login the server was made with, which is a superuser.
  const state = await (await request.get('/api/administration/database/state')).json()
  expect(state).toMatchObject({ login: 'postgres', loginIsSuperuser: true })

  await page.goto('/administration/engine')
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

  await page.goto('/administration/engine')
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
