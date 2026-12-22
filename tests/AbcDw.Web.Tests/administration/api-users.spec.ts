import type { Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'

// The API users, under Users on the Administration page: the users that systems sign in as
// with a token, listed apart from the people. One is added with a token that is shown once, the
// system is that user to the API, and its tokens are made and taken away in a dialog of its own.

const usersSection = (page: Page) => page.getByRole('region', { name: 'Users', exact: true })
const part = (page: Page, heading: string) =>
  usersSection(page).locator('.connections-part').filter({ has: page.getByRole('heading', { level: 3, name: heading, exact: true }) })
const people = (page: Page) => part(page, 'Users')
const apiUsers = (page: Page) => part(page, 'API users')

test('an API user is added with a token that is shown once, signs in with it, and has its tokens made and revoked', async ({
  page,
  playwright,
  baseURL,
}) => {
  test.slow()

  /** A client that holds nothing but a token: no session, and no header of a browser's client. */
  const carrying = (token: string) =>
    playwright.request.newContext({
      baseURL,
      extraHTTPHeaders: { Authorization: `Bearer ${token}` },
      storageState: { cookies: [], origins: [] },
    })

  await page.goto('/administration/users')
  await expect(apiUsers(page)).toContainText('There is no API user yet.')

  // It is a consumer or an engineer, and is added with what its first token is for.
  await apiUsers(page).getByRole('button', { name: 'New API user' }).click()
  const adding = page.getByRole('dialog', { name: 'New API user' })
  await adding.getByLabel('Name', { exact: true }).fill('nightly_refresh')
  await expect(adding.getByLabel('Role').locator('option')).toHaveText(['Consumer', 'Engineer'])
  await adding.getByLabel('Role').selectOption('Engineer')
  await expect(adding.getByLabel('Expires after')).toHaveValue('90')
  await expect(adding.getByRole('button', { name: 'Add API user' })).toBeDisabled()
  await adding.getByLabel('Token label').fill('Airflow production')
  await adding.getByRole('button', { name: 'Add API user' }).click()

  // The token is shown this once.
  const added = page.getByRole('dialog', { name: 'API user nightly_refresh was added' })
  await expect(added).toContainText('This token is shown once.')
  const token = await added.getByLabel('The token').inputValue()
  expect(token).toMatch(/^abcdw_[A-Za-z0-9_-]{43}$/)
  await added.getByRole('button', { name: 'Done' }).click()
  await expect(added).toBeHidden()

  // It is listed apart from the people, with how it stands with its tokens, and the token is nowhere on the page.
  const row = apiUsers(page).locator('tbody tr', { hasText: 'nightly_refresh' })
  await expect(row).toContainText('Engineer')
  await expect(row).toContainText('With a token')
  await expect(row).toContainText('1 token, which expires on')
  await expect(people(page).locator('tbody tr')).toHaveCount(1)
  await expect(people(page)).not.toContainText('nightly_refresh')
  await expect(page.locator('body')).not.toContainText(token)

  // The system signs in with it, and what it does is recorded under the API user's name.
  const system = await carrying(token)
  expect((await (await system.get('/api/session')).json()).user).toMatchObject({ name: 'nightly_refresh', role: 'Engineer' })
  const started = await system.post('/api/refreshes', { data: { all: true } })
  expect(started.status()).toBe(202)
  expect(await started.json()).toMatchObject({ requestedBy: 'nightly_refresh' })

  // Its tokens: the one it has was used, and is not taken away while it is the only one.
  await page.reload()
  await row.getByRole('button', { name: 'Tokens of API user nightly_refresh' }).click()
  const tokens = page.getByRole('dialog', { name: 'Tokens of API user nightly_refresh' })
  const first = tokens.locator('tbody tr', { hasText: 'Airflow production' })
  await expect(first).not.toContainText('Never')
  await expect(first.getByRole('button', { name: 'Revoke token Airflow production' })).toBeDisabled()

  // Another is made, under a label of its own, and is shown once like the first.
  await tokens.getByLabel('Token label').fill('Airflow production')
  await expect(tokens).toContainText('It has a token of that label already.')
  await expect(tokens.getByRole('button', { name: 'Make token' })).toBeDisabled()
  await tokens.getByLabel('Token label').fill('Airflow test')
  await tokens.getByLabel('Expires after').selectOption('30')
  await tokens.getByRole('button', { name: 'Make token' }).click()
  await expect(tokens.locator('tbody tr')).toHaveCount(2)
  const second = await tokens.getByLabel('The token').inputValue()
  expect(second).toMatch(/^abcdw_[A-Za-z0-9_-]{43}$/)
  expect(second).not.toBe(token)
  await expect(tokens.locator('tbody tr', { hasText: 'Airflow test' })).toContainText('Never')

  // The first is taken away, once that is said twice, and whatever signs in with it is refused.
  await first.getByRole('button', { name: 'Revoke token Airflow production' }).click()
  const asking = tokens.getByRole('group', { name: 'Revoke token Airflow production' })
  await expect(asking).toContainText('refused from then on')
  await asking.getByRole('button', { name: 'Revoke token' }).click()
  await expect(tokens.locator('tbody tr')).toHaveCount(1)
  await expect(tokens.locator('tbody')).not.toContainText('Airflow production')
  const refused = await system.get('/api/references')
  expect(refused.status()).toBe(401)
  expect(await refused.json()).toMatchObject({ code: 'token-not-taken' })
  const other = await carrying(second)
  expect((await other.get('/api/references')).status()).toBe(200)
  await tokens.locator('footer').getByRole('button', { name: 'Close' }).click()
  await expect(tokens).toBeHidden()
  await expect(row).toContainText('1 token, which expires on')

  // Kept from signing in, its tokens let nobody in. It is given no role of an administrator.
  await row.getByRole('button', { name: 'Change API user nightly_refresh' }).click()
  const changing = page.getByRole('dialog', { name: 'Change user nightly_refresh' })
  await expect(changing.getByLabel('Role').locator('option')).toHaveText(['Consumer', 'Engineer'])
  await changing.getByLabel('May sign in').uncheck()
  await changing.getByRole('button', { name: 'Change user' }).click()
  await expect(changing).toBeHidden()
  await expect(row).toContainText('May not sign in')
  expect((await other.get('/api/references')).status()).toBe(401)

  // Removed, it is gone with its tokens.
  await row.getByRole('button', { name: 'Remove API user nightly_refresh' }).click()
  await page.getByRole('dialog', { name: 'Remove user nightly_refresh' }).getByRole('button', { name: 'Remove user' }).click()
  await expect(apiUsers(page)).toContainText('There is no API user yet.')
  await system.dispose()
  await other.dispose()
})
