import type { Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// The descriptions of data sources and datasets: given when they are made or with the pencil at
// the top of their pages, kept with every revision under History, found by the search of the
// tree, and, for a dataset, shown with the comment the source keeps with the table behind it.

const described = (page: Page) => page.locator('.description-panel .described > .described-text')

const tree = (page: Page) => page.getByRole('complementary', { name: 'Connections, sources, and datasets' })

test('a source is described when it is made, described otherwise, and each is kept in its history', async ({ page }) => {
  await page.goto('/data-sources')

  await tree(page).getByRole('button', { name: 'New source that reads this database' }).click()
  const creating = page.getByRole('dialog', { name: 'New source' })
  await creating.getByLabel('ID').fill('erp')
  await creating.getByLabel('Description').fill('The tills of every shop.')
  await creating.getByRole('button', { name: 'Create source' }).click()
  await expect(page.getByRole('heading', { level: 2, name: 'erp' })).toBeVisible()
  await expect(described(page)).toHaveText('The tills of every shop.')

  // The pencil changes it, here to two lines, with why.
  await page.getByRole('button', { name: 'Change the description' }).click()
  const editing = page.getByRole('dialog', { name: 'Description of erp' })
  await expect(editing.getByLabel('Description')).toHaveValue('The tills of every shop.')
  await editing.getByLabel('Description').fill('The tills of every shop.\nRead nightly.')
  await editing.getByRole('button', { name: 'Review change' }).click()
  const changing = page.getByRole('dialog', { name: 'Change the description of erp' })
  await expect(changing.getByText('Insert 1 row into table data_source_registry.data_source_description')).toBeVisible()
  await changing.getByLabel('Why').fill('When it is read')
  await changing.getByRole('button', { name: 'Save description' }).click()
  await expect(changing).toBeHidden()
  await expect(described(page)).toHaveText('The tills of every shop.\nRead nightly.')

  // Its history has each revision, with what it said before and after.
  await page.getByRole('navigation', { name: 'Views of the source' }).getByRole('link', { name: 'History' }).click()
  const entries = page.locator('.timeline > li')
  await expect(entries.locator('.timeline-head .badge')).toHaveText(['Description changed', 'Description added'])
  await expect(entries.nth(0).locator('.description-values dd')).toHaveText([
    'The tills of every shop.',
    'The tills of every shop.\nRead nightly.',
  ])
  await expect(entries.nth(0).locator('.timeline-comment')).toHaveText('When it is read')
  await expect(entries.nth(1).locator('.description-values dd')).toHaveText(['none', 'The tills of every shop.'])

  // The tree finds it by the words of its description, and shows them when it is pointed at.
  const search = tree(page).getByRole('searchbox', { name: 'Find a connection, source, or dataset' })
  await search.fill('NIGHTLY')
  const found = tree(page).getByRole('link', { name: /^erp/ })
  await expect(found).toBeVisible()
  await expect(found).toHaveAttribute('title', 'The tills of every shop.\nRead nightly.')
  await search.fill('nothing like it')
  await expect(found).toBeHidden()
})

test('a dataset is described when it is registered and shows the comment the source keeps with its table', async ({
  app,
  page,
  request,
}) => {
  sql(
    readEnvironment(),
    `CREATE SCHEMA landed;
     CREATE TABLE landed.orders (order_id bigint PRIMARY KEY, amount numeric(12, 2));
     COMMENT ON TABLE landed.orders IS 'Every order the tills rang up.';`,
    app.database,
  )
  expect((await request.post('/api/data-sources', { data: { id: 'erp' } })).status()).toBe(201)
  await page.goto('/data-sources/sources/erp')

  await page.getByRole('button', { name: 'Register dataset' }).click()
  const registering = page.getByRole('dialog', { name: 'Register a dataset of erp' })
  await registering.getByLabel('Table or view').selectOption('landed.orders')
  await expect(registering.getByLabel('Dataset ID')).toHaveValue('orders')
  await registering.getByLabel('Description').fill('Orders, one row each.')
  await registering.getByRole('button', { name: 'Review' }).click()
  await page.getByRole('dialog', { name: 'Register dataset orders' }).getByRole('button', { name: 'Register dataset' }).click()

  // The source's list of datasets shows it when pointed at.
  await expect(page.locator('.detail-body table').getByRole('link', { name: 'orders', exact: true })).toHaveAttribute(
    'title',
    'Orders, one row each.',
  )

  await page.goto('/data-sources/sources/erp/datasets/orders')
  await expect(described(page)).toHaveText('Orders, one row each.')
  const sourceComment = page.locator('.description-panel .source-comment')
  await expect(sourceComment.locator('dt')).toHaveText('Source comment')
  await expect(sourceComment.locator('dd')).toHaveText('Every order the tills rang up.')

  // The form shows the source's comment, which cannot be changed there.
  await page.getByRole('button', { name: 'Change the description' }).click()
  const editing = page.getByRole('dialog', { name: 'Description of orders' })
  await expect(editing.locator('.quoted-comment')).toHaveText('Every order the tills rang up.')
  await editing.getByLabel('Description').fill('Every order, with what it came to.')
  await editing.getByRole('button', { name: 'Review change' }).click()
  await page
    .getByRole('dialog', { name: 'Change the description of orders' })
    .getByRole('button', { name: 'Save description' })
    .click()
  await expect(described(page)).toHaveText('Every order, with what it came to.')
  await expect(sourceComment.locator('dd')).toHaveText('Every order the tills rang up.')

  await page.getByRole('navigation', { name: 'Views of the dataset' }).getByRole('link', { name: 'History' }).click()
  await expect(page.locator('.timeline > li .timeline-head .badge').first()).toHaveText('Description changed')
  await expect(page.locator('.timeline > li').filter({ hasText: 'Description added' })).toHaveCount(1)

  // The tree finds the dataset by its description.
  await tree(page).getByRole('searchbox', { name: 'Find a connection, source, or dataset' }).fill('what it came to')
  await expect(tree(page).getByRole('link', { name: 'orders', exact: true })).toBeVisible()
})
