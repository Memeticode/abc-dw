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

test('a transformation is marked with tags on its Definition tab and in its form, found by them in the list, and its history says so', async ({
  page,
  request,
}) => {
  test.slow()
  // How long to wait for the page to show what a change did, which takes seconds while other tests run beside it.
  const afterChange = { timeout: 15_000 }
  for (const tag of [
    { name: 'gold', description: 'Ready for reports.', color: 'Yellow' },
    { name: 'silver', color: 'Gray' },
  ]) {
    expect((await request.post('/api/transformation-tags', { data: tag })).status()).toBe(201)
  }
  const tags: { id: number; name: string }[] = await (await request.get('/api/transformation-tags')).json()
  const gold = tags.find((tag) => tag.name === 'gold')!.id
  for (const [id, tagIds] of [
    ['orders', [gold]],
    ['customers', []],
  ] as const) {
    const registered = await request.post('/api/transformations', {
      data: {
        id,
        sql: 'SELECT CAST(1 AS bigint) AS id',
        columns: [{ name: 'id', dataKind: 'Int64', isNullable: false }],
        mergeKeyColumns: ['id'],
        tagIds,
      },
    })
    expect(registered.status(), await registered.text()).toBe(201)
  }

  // The Definition tab says the tags under the description, each as it is shown.
  await page.goto('/data-transformation/transformations/orders')
  const marks = page.getByRole('list', { name: 'Tags' }).locator('.tag-chip')
  await expect(marks).toHaveText(['gold'])
  await expect(marks.first()).toHaveClass(/tag-yellow/)

  // The pencil opens the tags there are, with the ones it has ticked. Nothing is saved until something differs.
  await page.getByRole('button', { name: 'Change the tags' }).click()
  const dialog = page.getByRole('dialog', { name: 'Tags of orders' })
  const save = dialog.getByRole('button', { name: 'Save' })
  await expect(dialog.getByRole('checkbox', { name: 'gold' })).toBeChecked()
  await expect(dialog.getByRole('checkbox', { name: 'silver' })).not.toBeChecked()
  await expect(save).toBeDisabled()
  await dialog.getByRole('checkbox', { name: 'silver' }).check()
  await dialog.getByRole('checkbox', { name: 'gold' }).uncheck()
  await dialog.getByLabel('Why').fill('Finance has not signed it off yet')
  await save.click()
  await expect(dialog).toBeHidden(afterChange)
  await expect(marks).toHaveText(['silver'], afterChange)

  // The history says which it was given and which were taken, and why, at the revision it was at.
  // The history of the definition is the first part of the History tab, above that of the validations.
  const entries = page.locator('details.section').first().locator('details.revision')
  await page.getByRole('navigation', { name: 'Views of the transformation' }).getByRole('link', { name: 'History' }).click()
  const latest = entries.first()
  await expect(latest.locator('summary')).toContainText('Tags changed')
  await expect(latest).toContainText('Finance has not signed it off yet')
  await expect(latest.locator('.tag-changes > div', { hasText: 'Tags given' }).locator('.tag-chip')).toHaveText(['silver'])
  await expect(latest.locator('.tag-changes > div', { hasText: 'Tags taken' }).locator('.tag-chip')).toHaveText(['gold'])
  const first = entries.last()
  await expect(first.locator('summary')).toContainText('Registered')
  await first.locator('summary').click()
  await expect(first.locator('.tag-changes > div', { hasText: 'Tags given' }).locator('.tag-chip')).toHaveText(['gold'])

  // The form of a transformation has the tags too, and a change there is one entry with everything it changed.
  await page.goto('/data-transformation/transformations/customers/change')
  const picker = page.getByRole('group', { name: 'Tags' })
  await expect(picker.getByRole('checkbox', { name: 'gold' })).not.toBeChecked()
  await picker.getByRole('checkbox', { name: 'gold' }).check()
  await page.getByLabel('Name').fill('Customers')
  await page.getByRole('button', { name: 'Change…' }).click()
  await page
    .getByRole('dialog', { name: 'Change transformation customers' })
    .getByRole('button', { name: 'Change', exact: true })
    .click()
  await expect(marks).toHaveText(['gold'], afterChange)
  await page.getByRole('navigation', { name: 'Views of the transformation' }).getByRole('link', { name: 'History' }).click()
  await expect(entries.first().locator('summary')).toContainText('the name and the tags')

  // The list narrows to the transformations of a tag, and finds one by the name of a tag.
  const list = page.getByRole('complementary', { name: 'Data transformation' })
  const items = list.locator('.pane-list .transformation-item')
  await expect(items).toHaveCount(2)
  const byTag = list.getByLabel('Show only the transformations that are marked with one tag')
  await expect(byTag.locator('option')).toHaveText(['Any tag', 'gold (1)', 'silver (1)'])
  await byTag.selectOption({ label: 'silver (1)' })
  await expect(items).toHaveText([/orders/])
  await byTag.selectOption({ label: 'Any tag' })
  await list.getByRole('searchbox', { name: 'Find a transformation' }).fill('gol')
  await expect(items).toHaveText([/customers/])

  // Metadata says how many transformations each tag marks, and deleting one warns which lose it.
  await list.getByRole('link', { name: 'Metadata', exact: true }).click()
  const rows = page.locator('table.tags > tbody > tr')
  await expect(rows.nth(0)).toContainText('gold')
  await expect(rows.nth(0).locator('td.num')).toHaveText('1')
  await page.getByRole('button', { name: 'Delete tag gold' }).click()
  const deleting = page.getByRole('dialog', { name: 'Delete tag gold' })
  await expect(deleting).toContainText('Transformations are marked with this tag.')
  await expect(deleting).toContainText('1 transformation is marked with it, and loses it: customers.')
  await deleting.getByRole('button', { name: 'Delete tag and take it from them' }).click()
  await expect(deleting).toBeHidden(afterChange)
  await expect(rows.locator('.tag-chip')).toHaveText(['silver'])

  // The transformation it marked has none now, and its history says the tag was taken from it.
  await page.goto('/data-transformation/transformations/customers?tab=history')
  const taken = entries.first()
  await expect(taken.locator('summary')).toContainText('Tags changed')
  await expect(taken.locator('.tag-changes > div', { hasText: 'Tags taken' }).locator('.tag-chip')).toHaveText(['gold'])
})

test('the graph has the tags of a transformation under its name, in a box that is taller for them', async ({ page, request }) => {
  for (const tag of [{ name: 'silver' }, { name: 'gold', color: 'Yellow' }]) {
    expect((await request.post('/api/transformation-tags', { data: tag })).status()).toBe(201)
  }
  const register = async (id: string, sql: string, tagIds: number[]) => {
    const answer = await request.post('/api/transformations', {
      data: { id, sql, columns: [{ name: 'id', dataKind: 'Int64', isNullable: false }], mergeKeyColumns: ['id'], tagIds },
    })
    expect(answer.status(), await answer.text()).toBe(201)
  }
  await register('landed', 'SELECT CAST(1 AS bigint) AS id', [])
  await register('orders', 'SELECT id FROM warehouse.landed', [1, 2])

  const boxOf = (id: string) =>
    page
      .locator('.dependency-graph .dependency-box')
      .filter({ has: page.locator('.dependency-label', { hasText: new RegExp(`^${id}$`) }) })
  const frameOf = async (id: string) => (await boxOf(id).locator('rect').first().boundingBox())!

  await page.goto('/data-transformation/graph')
  await expect(page.locator('.dependency-graph .dependency-box')).toHaveCount(2)

  // The one that is marked has its tags under its name, in order of their names, each in its colour.
  const tags = boxOf('orders').locator('.dependency-tag')
  await expect(tags).toHaveText(['gold', 'silver'])
  await expect(tags.nth(0)).toHaveClass(/tag-yellow/)
  await expect(tags.nth(1)).not.toHaveClass(/colored/)
  await expect(boxOf('orders').locator('title')).toHaveText(/Tags: gold, silver/)
  const frame = await frameOf('orders')
  const name = (await boxOf('orders').locator('.dependency-label').boundingBox())!
  for (const pill of [(await tags.nth(0).boundingBox())!, (await tags.nth(1).boundingBox())!]) {
    expect(pill.y).toBeGreaterThanOrEqual(name.y + name.height - 1)
    expect(pill.x).toBeGreaterThanOrEqual(frame.x)
    expect(pill.x + pill.width).toBeLessThanOrEqual(frame.x + frame.width)
    expect(pill.y + pill.height).toBeLessThanOrEqual(frame.y + frame.height)
  }

  // One without tags is drawn as it was, and is the shorter of the two.
  await expect(boxOf('landed').locator('.dependency-tag')).toHaveCount(0)
  expect((await frameOf('landed')).height).toBeLessThan(frame.height)

  // Laid out down, the tags stay in their box.
  await page.getByRole('button', { name: 'Vertical' }).click()
  await expect(async () => {
    const down = await frameOf('orders')
    const pill = (await tags.nth(1).boundingBox())!
    expect((await frameOf('landed')).y).toBeLessThan(down.y)
    expect(pill.y + pill.height).toBeLessThanOrEqual(down.y + down.height)
    expect(pill.x + pill.width).toBeLessThanOrEqual(down.x + down.width)
  }).toPass()

  // The graph of one transformation has them too, for it and for what it is drawn with.
  await page.goto('/data-transformation/transformations/landed?tab=dependencies')
  await expect(boxOf('orders').locator('.dependency-tag')).toHaveText(['gold', 'silver'])
  await expect(boxOf('landed').locator('.dependency-tag')).toHaveCount(0)
})
