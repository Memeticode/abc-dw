import type { APIRequestContext, Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'

// The description of a reference: what it holds and what it is for, at the top of its Definition
// tab, given in New reference or with the pencil beside it, kept in the history of its
// definition, and found by the search of the list.

/** Registers a reference keyed on a short code, with a description or none, through the API. */
async function createReference(request: APIRequestContext, id: string, description: string | null) {
  const answer = await request.post('/api/references', {
    data: {
      id,
      description,
      columns: [
        { name: 'code', dataKind: 'String', isNullable: false, maxLength: 10 },
        { name: 'name', dataKind: 'String' },
      ],
      keyColumns: ['code'],
    },
  })
  expect(answer.status(), await answer.text()).toBe(201)
}

const description = (page: Page) => page.locator('.description-panel .described-text')

test('a reference is described, described otherwise, and left without, each kept in the history of its definition', async ({ page, request }) => {
  await createReference(request, 'currency', null)
  await page.goto('/reference-data/currency')
  const editing = page.getByRole('dialog', { name: 'Description of currency' })

  // With none yet, the way to give it one is where it would be.
  await page.getByRole('button', { name: 'Add a description' }).click()
  await expect(editing.getByRole('button', { name: 'Review change' })).toBeDisabled()
  await editing.getByLabel('Description').fill('The currencies prices are kept in.')
  await editing.getByRole('button', { name: 'Review change' }).click()

  const describing = page.getByRole('dialog', { name: 'Describe currency' })
  await expect(describing.getByText('Give table reference.currency the comment')).toBeVisible()
  await describing.getByLabel('Why').fill('Say what it is')
  await describing.getByRole('button', { name: 'Save description' }).click()
  await expect(describing).toBeHidden()
  await expect(editing).toBeHidden()
  await expect(description(page)).toHaveText('The currencies prices are kept in.')

  // The pencil beside it changes it, here to two lines.
  await page.getByRole('button', { name: 'Change the description' }).click()
  await expect(editing.getByLabel('Description')).toHaveValue('The currencies prices are kept in.')
  await editing.getByLabel('Description').fill('The currencies prices are kept in.\nBy their ISO 4217 code.')
  await editing.getByRole('button', { name: 'Review change' }).click()
  await page
    .getByRole('dialog', { name: 'Change the description of currency' })
    .getByRole('button', { name: 'Save description' })
    .click()
  await expect(description(page)).toHaveText('The currencies prices are kept in.\nBy their ISO 4217 code.')

  // The history of the definition has each, with what it said before and after.
  await page.getByRole('navigation', { name: 'Views of the reference' }).getByRole('link', { name: 'History' }).click()
  const entries = page.locator('.timeline > li')
  await expect(entries).toHaveCount(3)
  await expect(entries.locator('.timeline-head .badge')).toHaveText(['Description changed', 'Description changed', 'Created'])
  await expect(entries.nth(0).locator('.description-values dd')).toHaveText([
    'The currencies prices are kept in.',
    'The currencies prices are kept in.\nBy their ISO 4217 code.',
  ])
  await expect(entries.nth(1).locator('.description-values dd')).toHaveText(['none', 'The currencies prices are kept in.'])
  await expect(entries.nth(1).locator('.timeline-comment')).toHaveText('Say what it is')

  // Emptied, it is taken away, which the history keeps too.
  const views = page.getByRole('navigation', { name: 'Views of the reference' })
  await views.getByRole('link', { name: 'Definition' }).click()
  await page.getByRole('button', { name: 'Change the description' }).click()
  await editing.getByLabel('Description').fill('  ')
  await expect(editing.getByText("An empty description takes the reference's away.")).toBeVisible()
  await editing.getByRole('button', { name: 'Review change' }).click()
  await page
    .getByRole('dialog', { name: 'Take away the description of currency' })
    .getByRole('button', { name: 'Take description away' })
    .click()
  await expect(page.getByRole('button', { name: 'Add a description' })).toBeVisible()
  await views.getByRole('link', { name: 'History' }).click()
  await expect(entries).toHaveCount(4)
  await expect(entries.nth(0).locator('.description-values dd').nth(1)).toHaveText('none')
})

test('a reference is created with the description given in New reference', async ({ page }) => {
  await page.goto('/reference-data')

  await page.getByRole('complementary', { name: 'References' }).getByRole('button', { name: 'New' }).click()
  const creating = page.getByRole('dialog', { name: 'New reference' })
  await creating.getByLabel('ID', { exact: true }).fill('unit')
  await creating.getByLabel('Description').fill('The units goods are counted in.')
  await creating.getByLabel('Name of column 1').fill('code')
  await creating.getByRole('button', { name: 'Create reference' }).click()

  await expect(page.getByRole('heading', { level: 2, name: 'unit' })).toBeVisible()
  await expect(description(page)).toHaveText('The units goods are counted in.')
})

test('the list finds a reference by the words of its description, and shows it when pointed at', async ({ page, request }) => {
  await createReference(request, 'currency', 'The currencies prices are kept in.')
  await createReference(request, 'country', 'The countries we ship to.')
  await createReference(request, 'unit', null)
  await page.goto('/reference-data')
  const list = page.getByRole('complementary', { name: 'References' })
  const search = list.getByRole('searchbox', { name: 'Find a reference' })

  await expect(list.locator('.pane-list a')).toHaveText(['country', 'currency', 'unit'])
  await search.fill('ship')
  await expect(list.locator('.pane-list a')).toHaveText(['country'])
  await search.fill('PRICES')
  await expect(list.locator('.pane-list a')).toHaveText(['currency'])
  await expect(list.getByRole('link', { name: 'currency' })).toHaveAttribute('title', 'The currencies prices are kept in.')

  // Its ID is still found as it was.
  await search.fill('uni')
  await expect(list.locator('.pane-list a')).toHaveText(['unit'])
  await search.fill('nothing like it')
  await expect(list.getByText('No reference has that in its ID or its description.')).toBeVisible()
})
