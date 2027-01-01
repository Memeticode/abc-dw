import type { Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// Environment variables: named values of the deployment, set under Environment on the
// Administration page, each with a kind, a value, and what it is for, and every change kept.

/** The list of the variables. */
const variables = (page: Page) => page.getByRole('table', { name: 'Environment variables', exact: true })

/** The list of the changes that were made to them. */
const changes = (page: Page) => page.getByRole('table', { name: 'Changes to environment variables' })

test('a variable is made, changed, and removed, each shown before it is done, and every change is kept', async ({ page }) => {
  await page.goto('/administration/environment')
  await expect(page.getByText('There is no variable yet.')).toBeVisible()
  await expect(changes(page)).toBeHidden()

  // A name that cannot be one is said to be so, and a number that is none is refused when it is reviewed.
  await page.getByRole('button', { name: 'New variable' }).click()
  const making = page.getByRole('dialog', { name: 'New variable' })
  await making.getByLabel('Name').fill('Retention Days')
  await expect(making.getByRole('alert')).toHaveText('A name is lower-case letters, digits, and underscores, and starts with a letter.')
  await expect(making.getByRole('button', { name: 'Review' })).toBeDisabled()
  await making.getByLabel('Name').fill('retention_days')
  await making.getByRole('group', { name: 'Kind of value' }).getByRole('button', { name: 'Integer' }).click()
  await expect(making.getByText('A number without decimals, such as 365 or -7.')).toBeVisible()
  await making.getByLabel('Value', { exact: true }).fill('a month')
  await making.getByRole('button', { name: 'Review' }).click()
  const refused = page.getByRole('dialog', { name: 'Make variable retention_days' })
  await expect(refused.getByText("'a month' is not a value environment variable 'retention_days' can have.")).toBeVisible()
  await refused.getByRole('button', { name: 'Cancel' }).click()

  // Put right, it is shown as the change it makes, and made once that is confirmed, with why.
  await making.getByLabel('Value', { exact: true }).fill('30')
  await making.getByLabel('Description').fill('How long orders are kept.')
  await making.getByRole('button', { name: 'Review' }).click()
  const make = page.getByRole('dialog', { name: 'Make variable retention_days' })
  await expect(make.getByText('Insert 1 row into table deployment_registry.environment_variable')).toBeVisible()
  await make.getByLabel('Why').fill('A month to start with')
  await make.getByRole('button', { name: 'Make variable' }).click()
  await expect(make).toBeHidden()
  await expect(making).toBeHidden()

  const row = variables(page).getByRole('row').filter({ hasText: 'retention_days' })
  await expect(row).toContainText('How long orders are kept.')
  await expect(row.getByRole('cell').nth(1)).toHaveText('Integer')
  await expect(row.getByRole('cell').nth(2)).toHaveText('30')
  await expect(row).toContainText('by e2e_admin')

  // Changed, the form starts from what it is, and its name stays as it is.
  await row.getByRole('button', { name: 'Change variable retention_days' }).click()
  const changing = page.getByRole('dialog', { name: 'Change variable retention_days' })
  await expect(changing.getByLabel('Name')).toHaveCount(0)
  await expect(changing.getByLabel('Value', { exact: true })).toHaveValue('30')
  await changing.getByLabel('Value', { exact: true }).fill('365')
  await changing.getByRole('button', { name: 'Review' }).click()
  await page.getByRole('dialog', { name: 'Change variable retention_days' }).last().getByRole('button', { name: 'Change variable' }).click()
  await expect(row.getByRole('cell').nth(2)).toHaveText('365')

  // A date is picked, and true or false is chosen.
  await page.getByRole('button', { name: 'New variable' }).click()
  await making.getByLabel('Name').fill('fiscal_year_start')
  await making.getByRole('group', { name: 'Kind of value' }).getByRole('button', { name: 'Date' }).click()
  await making.getByLabel('Value', { exact: true }).fill('2026-07-01')
  await making.getByRole('button', { name: 'Review' }).click()
  await page.getByRole('dialog', { name: 'Make variable fiscal_year_start' }).getByRole('button', { name: 'Make variable' }).click()
  await expect(variables(page).getByRole('row').filter({ hasText: 'fiscal_year_start' }).getByRole('cell').nth(2)).toHaveText('2026-07-01')

  await page.getByRole('button', { name: 'New variable' }).click()
  await making.getByLabel('Name').fill('strict_checks')
  await making.getByRole('group', { name: 'Kind of value' }).getByRole('button', { name: 'Boolean' }).click()
  await making.getByRole('group', { name: 'Value', exact: true }).getByRole('button', { name: 'False' }).click()
  await making.getByRole('button', { name: 'Review' }).click()
  await page.getByRole('dialog', { name: 'Make variable strict_checks' }).getByRole('button', { name: 'Make variable' }).click()
  await expect(variables(page).getByRole('row').filter({ hasText: 'strict_checks' }).getByRole('cell').nth(2)).toHaveText('false')

  // A name that is taken is said to be.
  await page.getByRole('button', { name: 'New variable' }).click()
  await making.getByLabel('Name').fill('retention_days')
  await expect(making.getByRole('alert')).toHaveText('There is a variable of that name already.')
  await making.getByRole('button', { name: 'Cancel' }).click()

  // Removed, it is gone from the list, and what it was stays among the changes.
  await row.getByRole('button', { name: 'Remove variable retention_days' }).click()
  const removing = page.getByRole('dialog', { name: 'Remove variable retention_days' })
  await removing.getByLabel('Why').fill('No longer used')
  await removing.getByRole('button', { name: 'Remove variable' }).click()
  await expect(removing).toBeHidden()
  await expect(variables(page).getByRole('row').filter({ hasText: 'retention_days' })).toHaveCount(0)

  const of = changes(page).getByRole('row').filter({ hasText: 'retention_days' })
  await expect(of).toHaveCount(3)
  await expect(of.nth(0)).toContainText('Removed')
  await expect(of.nth(0)).toContainText('Why: No longer used')
  await expect(of.nth(0)).toContainText('Nothing')
  await expect(of.nth(1)).toContainText('Changed its value')
  await expect(of.nth(1)).toContainText('365 (Integer)')
  await expect(of.nth(2)).toContainText('Made')
  await expect(of.nth(2)).toContainText('Why: A month to start with')
  await expect(of.nth(2)).toContainText('30 (Integer)')
})

test('a database that was set up before variables were kept says so, and has them once it is set up again', async ({
  app,
  page,
}) => {
  sql(readEnvironment(), 'DROP TABLE deployment_registry.environment_variable', app.database)
  await page.goto('/administration/environment')

  // What the deployment calls itself is there as before, and the variables say what is missing and where it is mended.
  await expect(page.locator('.environment-card')).toBeVisible()
  const section = page.getByRole('region', { name: 'Environment', exact: true })
  await expect(section.getByRole('heading', { level: 3, name: 'Variables' })).toBeVisible()
  await expect(section.getByText('Variables are kept in a table the database does not have yet.')).toBeVisible()
  await expect(page.getByRole('button', { name: 'New variable' })).toHaveCount(0)
  await section.getByRole('link', { name: 'Engine' }).click()
  await expect(page).toHaveURL(/\/administration\/engine$/)

  await page.getByRole('button', { name: 'Set up the database' }).click()
  await page.getByRole('dialog', { name: 'Set up the database' }).getByRole('button', { name: 'Set up the database' }).click()
  await page
    .getByRole('complementary', { name: 'Sections of Administration' })
    .getByRole('link', { name: 'Environment' })
    .click()

  await expect(page.getByText('There is no variable yet.')).toBeVisible()
  await expect(page.getByRole('button', { name: 'New variable' })).toBeVisible()
})
