import { expect, test } from '../support/app.ts'

// The ID of a reference, which is the name of its table: in lower case, like the IDs of sources,
// datasets, and transformations, which New reference says and the server keeps to.

test('a reference is created with an ID in lower case, and one with a capital in it is refused', async ({ page, request }) => {
  await page.goto('/reference-data')
  const list = page.getByRole('complementary', { name: 'References' })

  await list.getByRole('button', { name: 'New' }).click()
  const creating = page.getByRole('dialog', { name: 'New reference' })
  await expect(creating.getByText('Lower-case letters, digits, and single underscores, up to 40 characters.')).toBeVisible()
  await creating.getByLabel('ID', { exact: true }).fill('ref_Currency')
  await creating.getByLabel('Name of column 1').fill('code')
  await creating.getByRole('button', { name: 'Create reference' }).click()

  // The refusal says what an ID can hold, and nothing is created.
  await expect(creating.getByRole('alert')).toContainText(
    "The reference ID 'ref_Currency' must be 1 to 40 characters, start with a lower-case letter or underscore, and contain only lower-case ASCII letters, digits, and underscores.",
  )
  expect(await (await request.get('/api/references')).json()).toEqual([])

  // In lower case it is created, from the same form.
  await creating.getByLabel('ID', { exact: true }).fill('ref_currency')
  await creating.getByRole('button', { name: 'Create reference' }).click()
  await expect(page.getByRole('heading', { level: 2, name: 'ref_currency' })).toBeVisible()
  await expect(list.locator('.pane-list a')).toHaveText(['ref_currency'])

  // One is not found under another spelling of its ID either: the capital is refused, not folded.
  expect((await request.get('/api/references/Ref_Currency')).status()).toBe(400)
})
