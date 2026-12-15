import type { APIRequestContext } from '@playwright/test'
import { expect, test } from './support/app.ts'

// A reference that is created with constraints and indexes: they are picked in the New
// reference window, in the forms the Definition tab adds them with, and the reference is
// created with them or not at all, with one entry in the history of its definition.

const shots = process.env.LOOK_DIR

/** Registers a reference of regions, keyed on a short code, through the API. */
async function createRegions(request: APIRequestContext) {
  const answer = await request.post('/api/references', {
    data: {
      id: 'region',
      columns: [
        { name: 'code', dataKind: 'String', isNullable: false, maxLength: 10 },
        { name: 'label', dataKind: 'String', maxLength: 60 },
      ],
      keyColumns: ['code'],
    },
  })
  expect(answer.status(), await answer.text()).toBe(201)
}

test('a reference is created with the constraints and indexes picked in New reference', async ({ page, request }) => {
  await createRegions(request)
  await page.goto('/reference-data')
  await page.getByRole('complementary', { name: 'References' }).getByRole('button', { name: 'New' }).click()
  const creating = page.getByRole('dialog', { name: 'New reference' })

  // Nothing can be picked until a column has a name.
  await expect(creating.getByRole('button', { name: 'Add a constraint' })).toBeDisabled()
  await expect(creating.getByRole('button', { name: 'Add an index' })).toBeDisabled()
  await expect(creating.getByText('None beyond the one that keeps its key.')).toBeVisible()

  await creating.getByLabel('ID', { exact: true }).fill('product')
  await creating.getByLabel('Name of column 1').fill('code')
  await creating.getByLabel('Max length of column 1').fill('20')
  for (const [at, name, kind] of [
    [2, 'made_in', 'String'],
    [3, 'price', 'Decimal'],
    [4, 'rank', 'Int32'],
  ] as const) {
    await creating.getByRole('button', { name: 'Add column' }).click()
    await creating.getByLabel(`Name of column ${at}`).fill(name)
    await creating.getByLabel(`Kind of value of column ${at}`).selectOption(kind)
  }
  await creating.getByLabel('Max length of column 2').fill('10')

  // A foreign key, in the form the Definition tab has, on top of this one.
  await creating.getByRole('button', { name: 'Add a constraint' }).click()
  const constraint = page.getByRole('dialog', { name: 'Add a constraint' })
  await constraint.getByLabel('Reference to refer to').selectOption('region')
  await constraint.getByLabel('The column that refers to code of region').selectOption('made_in')
  await constraint.getByRole('button', { name: 'Add constraint' }).click()
  await expect(constraint).toBeHidden()
  await expect(creating.getByRole('button', { name: 'Add a constraint' })).toBeFocused()

  // A check.
  await creating.getByRole('button', { name: 'Add a constraint' }).click()
  await constraint.getByRole('button', { name: 'Check' }).click()
  await constraint.getByLabel('Column', { exact: true }).selectOption('price')
  await constraint.getByLabel('What it asks').selectOption({ label: 'is at least' })
  await constraint.getByLabel('Value').fill('0')
  await constraint.getByRole('button', { name: 'Add constraint' }).click()

  // An index.
  await creating.getByRole('button', { name: 'Add an index' }).click()
  const index = page.getByRole('dialog', { name: 'Add an index' })
  await index.getByLabel('Column 1 of the index').selectOption('rank')
  await index.getByLabel('Order of column 1').selectOption('descending')
  await index.getByLabel('Unique').check()
  await index.getByRole('button', { name: 'Add index' }).click()

  // They are listed as the page of a reference lists them, with the key the boxes say.
  const constraints = creating.getByRole('region', { name: 'Constraints' }).locator('tbody tr')
  await expect(constraints).toHaveText([
    /Primary key\s*code/,
    /Foreign key\s*made_in\s*refers to\s*region\s*\(code\)/,
    /Check\s*price\s*price is at least 0/,
  ])
  const indexes = creating.getByRole('region', { name: 'Indexes' }).locator('tbody tr')
  await expect(indexes).toHaveText([/rank descending\s*Yes/])

  // One follows a column that is given another name, and keeps the column from being removed.
  await creating.getByLabel('Name of column 2').fill('region')
  await expect(constraints.nth(1)).toHaveText(/Foreign key\s*region\s*refers to\s*region\s*\(code\)/)
  await expect(creating.getByRole('button', { name: 'Remove column 2' })).toBeDisabled()
  await expect(creating.getByRole('button', { name: 'Remove column 1' })).toBeEnabled()

  // One that was picked can be taken away again before anything is created.
  await creating.getByRole('button', { name: 'Add an index' }).click()
  await index.getByLabel('Column 1 of the index').selectOption('region')
  await index.getByRole('button', { name: 'Add index' }).click()
  await expect(indexes).toHaveCount(2)
  if (shots) {
    await page.screenshot({ path: `${shots}/new-reference.png`, fullPage: true })
  }
  await creating.getByRole('button', { name: 'Remove the index on region' }).click()
  await expect(indexes).toHaveCount(1)

  await creating.getByLabel('Why').fill('The catalogue starts here')
  await creating.getByRole('button', { name: 'Create reference' }).click()

  // The reference has them, on its Definition tab.
  await expect(page.getByRole('heading', { level: 2, name: 'product' })).toBeVisible()
  const definition = page.locator('.tab-content')
  await expect(definition.locator('details.section', { hasText: 'Constraints' }).locator('tbody tr')).toHaveText([
    /Primary key\s*code/,
    /Foreign key\s*region\s*refers to\s*region\s*\(code\)/,
    /Check\s*price\s*price is at least 0/,
  ])
  await expect(definition.locator('details.section', { hasText: 'Indexes' }).locator('tbody tr')).toHaveText([
    /rank descending\s*Yes/,
  ])

  // And its history has one entry for all of it.
  await page.getByRole('navigation', { name: 'Views of the reference' }).getByRole('link', { name: 'History' }).click()
  const entries = page.locator('.timeline > li')
  await expect(entries).toHaveCount(1)
  await expect(entries.locator('.timeline-head .badge')).toHaveText('Created')
  await expect(entries.locator('.timeline-comment')).toHaveText('The catalogue starts here')
  await expect(entries.getByLabel('What it was created with').locator('div')).toHaveText([
    /Foreign key\s*region to reference 'region' \(code\)/,
    /Check\s*price is at least 0/,
    /Index\s*unique, ordered by rank descending/,
  ])
  if (shots) {
    await page.screenshot({ path: `${shots}/history.png`, fullPage: true })
  }
})

test('what a new reference cannot be given is said, and nothing is created until it is put right', async ({ page, request }) => {
  await page.goto('/reference-data')
  await page.getByRole('complementary', { name: 'References' }).getByRole('button', { name: 'New' }).click()
  const creating = page.getByRole('dialog', { name: 'New reference' })
  await creating.getByLabel('ID', { exact: true }).fill('product')
  await creating.getByLabel('Name of column 1').fill('code')
  await creating.getByLabel('Max length of column 1').fill('20')
  await creating.getByRole('button', { name: 'Add column' }).click()
  await creating.getByLabel('Name of column 2').fill('label')
  await creating.getByLabel('Max length of column 2').fill('60')

  // A column that cannot be indexed as it is cannot be picked: the form says why.
  await creating.getByRole('button', { name: 'Add column' }).click()
  await creating.getByLabel('Name of column 3').fill('notes')
  await creating.getByRole('button', { name: 'Add an index' }).click()
  const index = page.getByRole('dialog', { name: 'Add an index' })
  await expect(index.getByLabel('Column 1 of the index').locator('option', { hasText: 'notes' })).toBeDisabled()
  await index.getByLabel('Column 1 of the index').selectOption('label')
  await index.getByRole('button', { name: 'Add index' }).click()

  // The column changes under the index it was picked for, which the server refuses in words.
  await creating.getByLabel('Max length of column 2').fill('')
  await creating.getByRole('button', { name: 'Create reference' }).click()
  await expect(creating.getByRole('alert')).toContainText(
    "An index of reference 'product' cannot be ordered by column 'label': it holds text of any length.",
  )
  expect(await (await request.get('/api/references')).json()).toEqual([])

  // Put right, it is created, with the index.
  await creating.getByLabel('Max length of column 2').fill('60')
  await creating.getByRole('button', { name: 'Create reference' }).click()
  await expect(page.getByRole('heading', { level: 2, name: 'product' })).toBeVisible()
  await expect(page.locator('.tab-content details.section', { hasText: 'Indexes' }).locator('tbody tr')).toHaveText([
    /label\s*No/,
  ])
})
