import type { APIRequestContext } from '@playwright/test'
import { expect, test } from '../support/app.ts'

// The Dependencies tab of a reference: the transformations that read it and those built on them.

/** Creates a reference of ranks, keyed on its code. */
async function createReference(request: APIRequestContext, id: string) {
  const answer = await request.post('/api/references', {
    data: {
      id,
      columns: [
        { name: 'code', dataKind: 'String', isNullable: false },
        { name: 'rank', dataKind: 'Int32' },
      ],
      keyColumns: ['code'],
    },
  })
  expect(answer.status(), await answer.text()).toBe(201)
}

/** Registers a transformation of one column, which reads what its SQL names. */
async function registerTransformation(request: APIRequestContext, id: string, sql: string) {
  const answer = await request.post('/api/transformations', {
    data: { id, sql, columns: [{ name: 'rank', dataKind: 'Int32' }], mergeKeyColumns: ['rank'] },
  })
  expect(answer.status(), await answer.text()).toBe(201)
}

test('a reference says which transformations read it and which are built on those, between its rows and its history', async ({ page, request }) => {
  await createReference(request, 'countries')
  await createReference(request, 'currencies')

  // Ranked reads the countries, top reads ranked, and apart reads neither.
  await registerTransformation(request, 'ranked', 'SELECT rank FROM reference.countries')
  await registerTransformation(request, 'top', 'SELECT rank FROM warehouse.ranked')
  await registerTransformation(request, 'apart', 'SELECT CAST(1 AS integer) AS rank')

  await page.goto('/reference-data/countries')
  const views = page.getByRole('navigation', { name: 'Views of the reference' })
  await expect(views.getByRole('link')).toHaveText(['Definition', 'Rows', 'Dependencies', 'History'])
  await views.getByRole('link', { name: 'Dependencies' }).click()
  await expect(page).toHaveURL(/\/reference-data\/countries\?tab=dependencies$/)
  await expect(page).toHaveTitle('countries · Dependencies · Reference Data · AbcDw')

  // The drawing is of the reference, which stands apart, with what is built on it and nothing else.
  const drawing = page.locator('.dependency-graph')
  const box = (label: string) =>
    drawing.locator('.dependency-box').filter({ has: page.locator('.dependency-label', { hasText: new RegExp(`^${label}$`) }) })
  await expect(drawing.locator('.dependency-box')).toHaveCount(3)
  await expect(box('reference\\.countries')).toContainClass('own')
  await expect(drawing.locator('.dependency-box.own')).toHaveCount(1)
  await expect(drawing.locator('.dependency-line')).toHaveCount(2)
  await expect(box('apart')).toHaveCount(0)

  // Listed: what depends on it itself, and what is reached through that.
  const lists = page.locator('.two-lists > div')
  await expect(lists.nth(0).getByRole('heading')).toHaveText('Depended on by')
  await expect(lists.nth(0).getByRole('link')).toHaveText(['ranked'])
  await expect(lists.nth(1).getByRole('heading')).toHaveText('Built on those')
  await expect(lists.nth(1).getByRole('link')).toHaveText(['top'])

  // A transformation leads to its own dependencies, which lead back to the reference.
  await box('ranked').click()
  await expect(page).toHaveURL(/\/transformations\/ranked\?tab=dependencies$/)
  await page.locator('.two-lists').getByRole('link', { name: 'reference.countries' }).click()
  await expect(page).toHaveURL(/\/reference-data\/countries$/)

  // A reference nothing reads says so.
  await page.goto('/reference-data/currencies?tab=dependencies')
  await expect(page.locator('.tab-content')).toContainText('No transformation depends on this reference.')
  await expect(page.locator('.dependency-graph')).toHaveCount(0)
})
