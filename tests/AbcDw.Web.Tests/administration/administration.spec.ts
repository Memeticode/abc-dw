import type { Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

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
  ['Agents', 'agents'],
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

test('the database card says which procedures are behind, and setting the database up makes them again', async ({
  app,
  page,
  request,
}) => {
  const registered = await request.post('/api/transformations', {
    data: {
      id: 'sales',
      sql: 'SELECT CAST(1 AS bigint) AS id',
      columns: [{ name: 'id', dataKind: 'Int64', isNullable: false }],
      mergeKeyColumns: ['id'],
    },
  })
  expect(registered.status(), await registered.text()).toBe(201)
  await page.goto('/administration/engine')
  const card = page.locator('.database-card', { hasText: 'ConnectionStrings:AbcDw' })
  await expect(card.locator('.database-card-header .badge')).toHaveText('Connected')
  await expect(card.getByRole('button', { name: 'Set up the database' })).toHaveCount(0)

  // As a version of AbcDw that wrote a load differently would have left it, and a procedure that is gone.
  sql(
    readEnvironment(),
    `CREATE OR REPLACE PROCEDURE transform.up_load_sales() LANGUAGE plpgsql AS $$ BEGIN DELETE FROM warehouse.sales; END $$;
     DROP PROCEDURE transform.up_delete_sales;`,
    app.database,
  )
  await page.reload()
  const behind = card.locator('.set-up')
  await expect(behind).toContainText('2 procedures of the transformations are not what this version of AbcDw generates')
  await expect(behind).toContainText('transform.up_load_sales, transform.up_delete_sales')
  await expect(behind).not.toContainText('The database lacks')

  // The transformation says where that is put right.
  const problems = await (await request.get('/api/transformations/sales')).json()
  expect(JSON.stringify(problems)).toContain('Setting up the database on the Administration page makes it again.')

  await behind.getByRole('button', { name: 'Set up the database' }).click()
  const confirming = page.getByRole('dialog', { name: 'Set up the database' })
  await expect(confirming).toContainText('Create or replace procedure transform.up_load_sales')
  await expect(confirming).toContainText('Create or replace procedure transform.up_delete_sales')
  await expect(confirming).not.toContainText('up_create_sales')
  await confirming.getByRole('button', { name: 'Set up the database' }).click()
  await expect(card.locator('.set-up')).toHaveCount(0)

  const state = await (await request.get('/api/administration/database/state')).json()
  expect(state.outdatedProcedures).toEqual([])
})
