import type { APIRequestContext, Page } from '@playwright/test'
import { expect, test } from './support/app.ts'

// The name and the description of a transformation: first on its Definition tab, above its SQL,
// while its header keeps to where its rows are published and how far it got; found by the search
// of the list; and kept with their lines by the Change form.

/** Registers a transformation of one column, with a name and a description or without. */
async function registerTransformation(
  request: APIRequestContext,
  id: string,
  name: string | null,
  description: string | null,
) {
  const answer = await request.post('/api/transformations', {
    data: {
      id,
      name,
      description,
      sql: 'SELECT CAST(1 AS bigint) AS id',
      columns: [{ name: 'id', dataKind: 'Int64', isNullable: false }],
      mergeKeyColumns: ['id'],
    },
  })
  expect(answer.status(), await answer.text()).toBe(201)
}

/** What the Definition tab says against one label, such as Name. */
const fact = (page: Page, label: string) =>
  page.locator('.detail-body .facts .values > div').filter({ has: page.locator('dt', { hasText: label }) }).locator('dd')

test('the name and the description of a transformation are on its Definition tab, above its SQL', async ({ page, request }) => {
  await registerTransformation(request, 'enriched', 'Enriched activities', 'Activities with their accounts.\nOne row each.')
  await page.goto('/data-transformation/transformations/enriched')

  const header = page.locator('.detail-header')
  await expect(header.getByRole('heading', { name: 'enriched' })).toBeVisible()
  await expect(header).toContainText('published in warehouse.enriched · revision 1')
  await expect(header).not.toContainText('Enriched activities')
  await expect(header).not.toContainText('Activities with their accounts.')

  await expect(fact(page, 'Name')).toHaveText('Enriched activities')
  // Text of several lines is shown as it was written.
  await expect(fact(page, 'Description')).toHaveText('Activities with their accounts.\nOne row each.')
  await expect(fact(page, 'Description')).toHaveCSS('white-space', 'pre-wrap')

  const facts = await page.locator('.detail-body .facts').boundingBox()
  const sql = await page.getByRole('heading', { name: 'SQL' }).boundingBox()
  expect(facts!.y + facts!.height).toBeLessThan(sql!.y)

  // The other tabs are about other things, and say neither.
  await page.getByRole('link', { name: 'Rows' }).click()
  await expect(page.locator('.facts')).toHaveCount(0)
})

test('a transformation without a name or a description says it has none', async ({ page, request }) => {
  await registerTransformation(request, 'plain', null, null)
  await page.goto('/data-transformation/transformations/plain')

  await expect(fact(page, 'Name')).toHaveText('None')
  await expect(fact(page, 'Description')).toHaveText('None')
  await expect(page.locator('.detail-header')).toContainText('published in warehouse.plain · revision 1')
})

test('the list finds a transformation by the words of its description, and shows it when pointed at', async ({ page, request }) => {
  await registerTransformation(request, 'enriched', 'Enriched activities', 'Activities with their accounts.')
  await registerTransformation(request, 'plain', null, null)
  await page.goto('/data-transformation')
  const list = page.getByRole('complementary', { name: 'Data transformation' })
  const search = list.getByRole('searchbox', { name: 'Find a transformation' })

  await search.fill('ACCOUNTS')
  await expect(list.locator('.pane-list a')).toHaveCount(1)
  const enriched = list.locator('.pane-list a').filter({ hasText: 'enriched' })
  await expect(enriched).toHaveAttribute('title', 'Enriched activities\n\nActivities with their accounts.')

  // Its ID and its name are still found as they were.
  await search.fill('pla')
  await expect(list.locator('.pane-list a').filter({ hasText: 'plain' })).toBeVisible()
  await expect(list.locator('.pane-list a').filter({ hasText: 'plain' })).not.toHaveAttribute('title')
  await search.fill('enriched act')
  await expect(enriched).toBeVisible()
  await search.fill('nothing like it')
  await expect(list.getByText('No transformation has that in its ID, its name, or its description.')).toBeVisible()
})

test('the Change form keeps the lines of a description, and a change to them is kept', async ({ page, request }) => {
  await registerTransformation(request, 'enriched', null, 'Activities with their accounts.\nOne row each.')
  await page.goto('/data-transformation/transformations/enriched/change')

  const description = page.getByLabel('Description')
  await expect(description).toHaveValue('Activities with their accounts.\nOne row each.')
  await description.fill('Activities with their accounts.\nOne row each.\nClosed accounts too.')
  await page.getByRole('button', { name: 'Change…' }).click()
  await page
    .getByRole('dialog', { name: 'Change transformation enriched' })
    .getByRole('button', { name: 'Change', exact: true })
    .click()

  await expect(fact(page, 'Description')).toHaveText('Activities with their accounts.\nOne row each.\nClosed accounts too.')
})
