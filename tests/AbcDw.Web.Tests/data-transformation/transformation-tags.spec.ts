import { expect, test } from '../support/app.ts'

// The tags transformations can be marked with, the first part of the Metadata page: one is
// created with a name, what it means, and a colour, listed with the others by name, given
// another name, and deleted. The form refuses a name another tag has before the server does.

test('a tag is created with a color, listed by name, given another name, and deleted', async ({ page }) => {
  // The list of the feature ends with Metadata, which opens beside it as the graph does.
  await page.goto('/data-transformation')
  const list = page.getByRole('complementary', { name: 'Data transformation' })
  await expect(list.locator('.list-pane-heading')).toHaveText(['Graph', 'Refresh', 'Transformations', 'Metadata'])
  await list.getByRole('link', { name: 'Metadata', exact: true }).click()
  await expect(page).toHaveURL(/\/data-transformation\/metadata$/)
  await expect(page).toHaveTitle(/^Metadata/)
  await expect(list.getByRole('link', { name: 'Metadata', exact: true })).toHaveAttribute('aria-current', 'page')
  await expect(page.getByRole('heading', { name: 'Tags', exact: true })).toBeVisible()
  await expect(page.getByText('There are no tags yet.')).toBeVisible()

  // A tag needs a name. The form shows the tag as it will look, in the colour that is chosen.
  await page.getByRole('button', { name: 'New tag' }).click()
  const form = page.getByRole('dialog', { name: 'New tag' })
  const create = form.getByRole('button', { name: 'Create tag' })
  await expect(form.getByLabel('Name')).toBeFocused()
  await expect(create).toBeDisabled()
  await form.getByLabel('Name').fill('gold')
  await form.getByLabel('Description').fill('Ready for reports.')
  await expect(form.getByRole('radio', { name: 'None' })).toBeChecked()
  await form.getByRole('radio', { name: 'Yellow' }).check()
  const preview = form.getByLabel('The tag as it will look').locator('.tag-chip')
  await expect(preview).toHaveText('gold')
  await expect(preview).toHaveClass(/tag-yellow/)
  await create.click()
  await expect(form).toBeHidden()

  // It is listed as it looks, with what it means and who saved it.
  const rows = page.locator('table.tags > tbody > tr')
  await expect(rows).toHaveCount(1)
  await expect(rows.first().locator('.tag-chip')).toHaveText('gold')
  await expect(rows.first().locator('.tag-chip')).toHaveClass(/tag-yellow/)
  await expect(rows.first()).toContainText('Ready for reports.')
  await expect(rows.first()).toContainText(/by \w+/)

  // Two more, one without a colour. The tags are listed by name, whatever their capitals.
  await page.getByRole('button', { name: 'New tag' }).click()
  await form.getByLabel('Name').fill('Silver')
  await create.click()
  await expect(form).toBeHidden()
  await page.getByRole('button', { name: 'New tag' }).click()
  await form.getByLabel('Name').fill('bronze')
  await form.getByRole('radio', { name: 'Orange' }).check()
  await create.click()
  await expect(form).toBeHidden()
  await expect(rows.locator('.tag-chip')).toHaveText(['bronze', 'gold', 'Silver'])
  await expect(rows.nth(2).locator('.tag-chip')).not.toHaveClass(/colored/)
  await expect(rows.nth(2)).toContainText('None')

  // A name another tag has is refused as it is typed, also when only its capitals differ.
  await page.getByRole('button', { name: 'New tag' }).click()
  await form.getByLabel('Name').fill('GOLD')
  await expect(form.getByRole('alert')).toHaveText(
    /There is a tag gold already\.\s*Names that differ only in their capitals count as the same\./,
  )
  await expect(create).toBeDisabled()
  await form.getByRole('button', { name: 'Cancel' }).click()
  await expect(form).toBeHidden()

  // Given another name and no colour, it is the same tag, in its new place in the list.
  await page.getByRole('button', { name: 'Change tag gold' }).click()
  const change = page.getByRole('dialog', { name: 'Change tag gold' })
  const save = change.getByRole('button', { name: 'Save' })
  await expect(change.getByLabel('Name')).toHaveValue('gold')
  await expect(change.getByLabel('Description')).toHaveValue('Ready for reports.')
  await expect(change.getByRole('radio', { name: 'Yellow' })).toBeChecked()
  await expect(save).toBeDisabled()
  await change.getByLabel('Name').fill('Trusted')
  await change.getByRole('radio', { name: 'None' }).check()
  await save.click()
  await expect(change).toBeHidden()
  await expect(rows.locator('.tag-chip')).toHaveText(['bronze', 'Silver', 'Trusted'])
  await expect(rows.nth(2)).toContainText('Ready for reports.')
  await expect(rows.nth(2).locator('.tag-chip')).not.toHaveClass(/colored/)

  // Deleted, once what that does was looked over, it is gone, and the page that is opened anew says the same.
  await page.getByRole('button', { name: 'Delete tag Silver' }).click()
  const deleting = page.getByRole('dialog', { name: 'Delete tag Silver' })
  await expect(deleting).toContainText('What this will do')
  await deleting.getByRole('button', { name: 'Delete tag' }).click()
  await expect(deleting).toBeHidden()
  await expect(rows.locator('.tag-chip')).toHaveText(['bronze', 'Trusted'])
  await page.reload()
  await expect(rows.locator('.tag-chip')).toHaveText(['bronze', 'Trusted'])
})
