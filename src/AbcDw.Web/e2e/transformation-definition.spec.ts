import type { APIRequestContext, Page } from '@playwright/test'
import { expect, test } from './support/app.ts'

// The Definition tab of a transformation: what it is called and what it is for come first,
// above its SQL, and its header keeps to where its rows are published and how far it got.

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
      idColumns: ['id'],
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
