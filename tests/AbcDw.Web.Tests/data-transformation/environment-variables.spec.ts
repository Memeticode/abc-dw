import type { APIRequestContext } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// Environment variables in the SQL of a transformation: the form says how one is named and
// which there are, the SQL is looked at and registered with the variable's value, and a
// variable that is given another value has the view made again and the table marked until it
// is refreshed.

async function refresh(request: APIRequestContext, id: string) {
  const started = await (await request.post('/api/refreshes', { data: { transformationIds: [id] } })).json()
  await expect
    .poll(async () => (await (await request.get(`/api/refreshes/${started.id}`)).json()).status, { timeout: 20_000 })
    .toBe('Succeeded')
}

test('SQL names a variable, and giving the variable another value marks the table until it is refreshed', async ({
  app,
  page,
  request,
}) => {
  test.slow()
  sql(
    readEnvironment(),
    `CREATE SCHEMA landed;
     CREATE TABLE landed.orders (order_id bigint PRIMARY KEY, customer text, amount numeric(12, 2));
     INSERT INTO landed.orders VALUES (1, 'acme', 10.5), (2, 'globex', 20), (3, 'initech', 30);`,
    app.database,
  )
  expect((await request.post('/api/data-sources', { data: { id: 'erp' } })).status()).toBe(201)
  const dataset = await request.post('/api/data-sources/erp/datasets', {
    data: { id: 'orders', backingRelation: { schema: 'landed', name: 'orders' }, columns: ['order_id', 'customer', 'amount'] },
  })
  expect(dataset.status(), await dataset.text()).toBe(201)
  const made = await request.put('/api/administration/environment/variables/least_amount', {
    data: { kind: 'Decimal', value: '15', description: 'The least amount an order counts from.' },
  })
  expect(made.status(), await made.text()).toBe(200)

  // The form says how a variable is named and which there are.
  await page.goto('/data-transformation/new')
  await page.getByLabel('ID', { exact: true }).fill('sales')
  await expect(page.getByText('name an environment variable with the tag {env:name}')).toBeVisible()
  await expect(page.getByText('least_amount', { exact: true })).toHaveAttribute(
    'title',
    'Decimal: 15\nThe least amount an order counts from.',
  )
  const box = page.getByRole('textbox', { name: 'SQL', exact: true })

  // A variable there is none of is said when the SQL is looked at, with its name.
  await box.fill('select order_id, customer, amount from source_erp.orders where amount >= {env:smallest}')
  await page.getByRole('button', { name: 'Preview' }).click()
  await expect(page.getByText("The SQL names the environment variable 'smallest', and there is no variable of that name.")).toBeVisible()

  // Laid out, the tag stays as it stands, and the SQL is looked at with the value where the tag is.
  await box.fill('select order_id, customer, amount from source_erp.orders where amount >= {env:least_amount}')
  await page.getByRole('button', { name: 'Format', exact: true }).click()
  await expect(page.locator('.sql-editor').first()).toContainText('{env:least_amount}')
  await page.getByRole('button', { name: 'Preview' }).click()
  await page.getByRole('checkbox', { name: 'Column order_id is part of the merge key' }).check()
  await page.getByRole('button', { name: 'Register…' }).click()
  const registering = page.getByRole('dialog', { name: 'Register transformation sales' })
  await registering.getByRole('button', { name: 'Register', exact: true }).click()
  await expect(page).toHaveURL(/\/data-transformation\/transformations\/sales$/, { timeout: 15_000 })
  await refresh(request, 'sales')

  // The variable says what names it, and is not removed or made another kind while that is so.
  await page.goto('/administration/environment')
  const variables = page.getByRole('table', { name: 'Environment variables', exact: true })
  const row = variables.getByRole('row').filter({ hasText: 'least_amount' })
  await expect(row.getByRole('link', { name: 'sales' })).toHaveAttribute('href', '/data-transformation/transformations/sales')
  await expect(row.getByRole('button', { name: 'Remove variable least_amount' })).toBeDisabled()
  await row.getByRole('button', { name: 'Change variable least_amount' }).click()
  const changing = page.getByRole('dialog', { name: 'Change variable least_amount' })
  await expect(changing.getByRole('group', { name: 'Kind of value' }).getByRole('button', { name: 'Text' })).toBeDisabled()
  await expect(changing.getByText('SQL names this variable, so it stays of this kind.')).toBeVisible()

  // Given another value, the change shows that the view is made again, and makes it.
  await changing.getByLabel('Value', { exact: true }).fill('25')
  await changing.getByRole('button', { name: 'Review' }).click()
  const confirm = page.getByRole('dialog', { name: 'Change variable least_amount' }).last()
  await expect(confirm.getByText('The views of what names it are made again with the value')).toBeVisible()
  await expect(confirm.getByText(/Create or replace view transform\.v_input_sales/)).toBeVisible()
  await confirm.getByRole('button', { name: 'Change variable' }).click()
  await expect(row.getByRole('cell').nth(2)).toHaveText('25')

  // The table keeps the rows it was loaded with, and its page says with which value.
  await row.getByRole('link', { name: 'sales' }).click()
  await expect(page.locator('.detail-title').getByText('Earlier values')).toBeVisible()
  const note = page.getByRole('status').filter({ hasText: 'earlier value of an environment variable' })
  await expect(note).toContainText('least_amount was 15 when the table was loaded')
  await expect(note).toContainText('A reload brings every row to it')
  await expect(page.locator('.detail-header')).toContainText('2 rows published')

  // A refresh loads with the value there is now, and the page says no more of an earlier one.
  await refresh(request, 'sales')
  await page.reload()
  await expect(page.locator('.detail-header')).toContainText('1 row published')
  await expect(page.locator('.detail-title').getByText('Earlier values')).toHaveCount(0)
  await expect(note).toHaveCount(0)
})
