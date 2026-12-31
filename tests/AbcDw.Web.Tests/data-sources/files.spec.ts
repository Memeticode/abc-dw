import { mkdirSync, writeFileSync } from 'node:fs'
import os from 'node:os'
import path from 'node:path'
import type { APIRequestContext, Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { runDir } from '../support/environment.ts'

// Files: a connection to a directory is made under Connections, and a source of files is made in
// one go from the tree, with which files of a directory it reads and the columns that are
// chosen for it. The source is one feed with one table, so it is loaded and read on its own page.

/**
 * Where these tests keep their files. Each test makes a directory of its own under it. It is
 * apart from the folder the hosts of the tests run from, which no connection can go to.
 */
const shares = path.join(os.tmpdir(), 'abcdw-e2e-files')

const header = 'Order ID,Customer,Amount,Ordered On\n'

let made = 0

/** A directory of a test's own, with a directory `exports` in it, and that directory's path. */
function createShare(): { share: string; exports: string } {
  const share = path.join(shares, `share_${process.pid}_${Date.now().toString(36)}_${made++}`)
  const exports = path.join(share, 'exports')
  mkdirSync(exports, { recursive: true })
  return { share, exports }
}

const tree = (page: Page) => page.getByRole('complementary', { name: 'Connections, sources, and datasets' })

async function created(request: APIRequestContext, address: string, data: unknown) {
  const answer = await request.post(address, { data })
  expect(answer.status(), await answer.text()).toBe(201)
}

/** A connection `finance_share`, and a source `orders` of the orders files in its directory `exports`. */
async function createOrders(request: APIRequestContext, share: string) {
  await created(request, '/api/directory-connections', { id: 'finance_share', path: share })
  await created(request, '/api/data-sources', {
    id: 'orders',
    connectionId: 'finance_share',
    directory: 'exports',
    files: {
      pattern: 'orders_*.csv',
      columns: [
        { name: 'order_id', dataKind: 'Int64', isNullable: false, header: 'Order ID' },
        { name: 'customer', dataKind: 'String', header: 'Customer' },
        { name: 'amount', dataKind: 'Decimal', header: 'Amount' },
      ],
    },
  })
}

test('a directory is connected to, and a source of its files is made in one go, loaded, and read', async ({ page }) => {
  test.slow()
  const { share, exports } = createShare()
  writeFileSync(path.join(exports, 'orders_01.csv'), `${header}1,acme,10.5,2026-01-02\n2,globex,20,2026-01-03\n`)
  writeFileSync(path.join(exports, 'orders_02.csv'), `${header}3,initech,30,2026-01-04\n`)

  // A connection to a directory is made under Connections, and making it is what lets the directory be read.
  await page.goto('/data-sources')
  await expect(tree(page).getByRole('heading')).toHaveText(['Connections', 'Databases', 'Files'])
  const directories = page.locator('.connections-part').filter({ has: page.getByRole('heading', { name: 'Directories' }) })
  await expect(directories.getByText("The host's own folders are never read")).toBeVisible()
  await expect(directories.getByText('This deployment limits connections')).toBeHidden()
  await directories.getByRole('button', { name: 'New directory' }).click()
  const connecting = page.getByRole('dialog', { name: 'New directory' })
  await connecting.getByLabel('ID').fill('finance_share')

  // Trying says why a directory cannot be read: it is the host's own, or it is not there.
  await connecting.getByLabel('Directory').fill(runDir)
  await connecting.getByRole('button', { name: 'Try' }).click()
  await expect(connecting.getByRole('alert')).toContainText("it is one of the host's own folders, is in one, or holds one")
  await connecting.getByLabel('Directory').fill(path.join(share, 'missing'))
  await connecting.getByRole('button', { name: 'Try' }).click()
  await expect(connecting.getByRole('alert')).toContainText(
    `The directory was not read. The directory ${path.join(share, 'missing')} is not there, as the host sees it.`,
  )

  await connecting.getByLabel('Directory').fill(share)
  await connecting.getByRole('button', { name: 'Try' }).click()
  await expect(connecting.getByText('The directory can be read. It holds 1 directory and 0 files.')).toBeVisible()
  await connecting.getByRole('button', { name: 'Review' }).click()
  const confirming = page.getByRole('dialog', { name: 'Create connection finance_share' })
  await confirming.getByRole('button', { name: 'Create connection' }).click()
  await expect(confirming).toBeHidden()
  await expect(connecting).toBeHidden()
  const row = directories.getByRole('row').filter({ hasText: 'finance_share' })
  await expect(row.getByText('Readable')).toBeVisible()
  await expect(row.getByText('1 directory, 0 files')).toBeVisible()

  // The tree has no source of files yet, and the control beside Files makes one. It starts in the
  // connection's own directory, which holds no file, and goes on into the directory that does.
  await expect(tree(page).getByText('No source of files yet.')).toBeVisible()
  await tree(page).getByRole('button', { name: 'New source of files' }).click()
  const making = page.getByRole('dialog', { name: 'New source of files' })
  await expect(making.getByLabel('Connection')).toHaveValue('finance_share')
  await expect(making.getByText('This directory holds no file. Choose a directory in it to look there.')).toBeVisible()
  await making.getByLabel('Directory', { exact: true }).selectOption('exports')

  // The files that differ only in their digits are proposed as one feed, under an ID made of their name.
  await expect(making.getByLabel('File to look at')).toHaveValue('orders_01.csv')
  await expect(making.getByLabel('Files of the source')).toHaveValue('orders_*.csv')
  await expect(making.getByText('It takes 2 files now: orders_01.csv, orders_02.csv.')).toBeVisible()
  await expect(making.getByLabel('Source ID')).toHaveValue('orders')
  await expect(making.getByText('source_orders.orders')).toBeVisible()

  // The file is shown as it is read: its columns, a name and a kind proposed for each, and its first values.
  const columns = making.getByRole('table', { name: 'Columns of orders_01.csv' })
  await expect(columns.getByRole('row')).toHaveCount(5)
  await expect(columns.getByLabel('Name of Order ID in the source')).toHaveValue('order_id')
  await expect(columns.getByLabel('Kind of value of Order ID')).toHaveValue('Int64')
  await expect(columns.getByLabel('Kind of value of Amount')).toHaveValue('Decimal')
  await expect(columns.getByLabel('Kind of value of Ordered On')).toHaveValue('Date')
  await expect(columns.getByRole('row').filter({ hasText: 'Customer' })).toContainText('acme · globex')

  // A column is left out, another given another name, and the source is made once that is confirmed.
  await columns.getByLabel('Ordered On is a column of the source').uncheck()
  await columns.getByLabel('Name of Customer in the source').fill('customer_name')
  await columns.getByLabel('Order ID allows null').uncheck()
  await making.getByLabel('Description').fill('What finance exports each night.')
  await making.getByRole('button', { name: 'Review' }).click()
  const make = page.getByRole('dialog', { name: 'Make source orders' })
  await expect(make.getByText(/Create table ingest_orders\.orders with columns/)).toBeVisible()
  await make.getByRole('button', { name: 'Make source' }).click()
  await expect(make).toBeHidden()
  await expect(making).toBeHidden()

  // The source and its table are one page, which says what it reads, that nothing has been copied yet, and its columns.
  await expect(page).toHaveURL(/\/data-sources\/sources\/orders$/)
  await expect(page.getByRole('heading', { level: 2, name: 'orders' })).toBeVisible()
  await expect(page.locator('.detail-title').getByText('Readable')).toBeVisible()
  await expect(page.locator('.detail-header')).toContainText('read as source_orders.orders')
  await expect(page.locator('.detail-header')).toContainText('rows are copied from the files orders_*.csv of exports')
  await expect(page.locator('.freshness')).toHaveText('Not loaded yet')
  await expect(page.getByText('What finance exports each night.')).toBeVisible()
  await expect(page.getByText('Added by AbcDw: the name of the file the row was copied from.')).toBeVisible()
  await expect(page.getByRole('table', { name: 'Where each column is found in a file' }).getByRole('row')).toHaveText([
    /Column/,
    /order_id\s*Order ID/,
    /customer_name\s*Customer/,
    /amount\s*Amount/,
  ])

  // Under Files in the tree it is one row, with nothing under it.
  await expect(tree(page).getByRole('link', { name: 'orders', exact: true })).toHaveAttribute(
    'title',
    'What finance exports each night.\n\nReads files of exports of connection finance_share',
  )
  await expect(tree(page).getByText('No source of files yet.')).toBeHidden()

  // Load… copies the files, and says what it did.
  await page.getByRole('button', { name: 'Load…' }).click()
  const loading = page.getByRole('dialog', { name: 'Load orders' })
  await expect(loading.getByText('The next incremental load copies 2 new files.')).toBeVisible()
  await loading.getByLabel('Why').fill('First load')
  await loading.getByRole('button', { name: 'Load', exact: true }).click()
  await expect(loading.getByText('Load 1 succeeded. Copied 2 files, which added 3 rows.')).toBeVisible()
  await loading.getByRole('button', { name: 'Done' }).click()
  await expect(page.locator('.freshness')).toContainText('Copied')
  await expect(page.locator('.freshness')).toContainText('2 files · 3 rows')

  // Files has each file with what it is to the source, and the loads under them.
  const views = page.getByRole('navigation', { name: 'Views of the source' })
  await expect(views.getByRole('link')).toHaveText(['Definition', 'Rows', 'Files', 'Dependencies', 'History'])
  await views.getByRole('link', { name: 'Files' }).click()
  const listed = page.getByRole('table', { name: 'Files of the source' })
  await expect(listed.getByRole('row').filter({ hasText: 'orders_01.csv' })).toContainText('Loaded')
  await expect(listed.getByRole('row').filter({ hasText: 'orders_02.csv' })).toContainText('Loaded')
  await expect(page.getByText('An incremental load would copy nothing')).toBeVisible()
  const loads = page.getByRole('table', { name: 'Loads of the source' })
  await expect(loads.getByRole('row').nth(1)).toContainText('Copied 2 files, which added 3 rows.')
  await expect(loads.getByRole('row').nth(1)).toContainText('Why: First load')

  // Its rows are read as those of any dataset are, each with the file it came from.
  await views.getByRole('link', { name: 'Rows' }).click()
  await expect(page.getByRole('cell', { name: 'initech' })).toBeVisible()
  await expect(page.getByRole('cell', { name: 'orders_02.csv' })).toBeVisible()

  // The address of its table as a dataset leads to the same page, with the same view.
  await page.goto('/data-sources/sources/orders/datasets/orders?tab=files')
  await expect(page).toHaveURL(/\/data-sources\/sources\/orders\?tab=files$/)
  await expect(page.getByRole('table', { name: 'Files of the source' })).toBeVisible()

  // The connection's page lists the sources that read its files.
  await page.goto('/data-sources/directories/finance_share')
  await expect(page.getByRole('heading', { level: 3, name: 'Sources that read its files' })).toBeVisible()
  await expect(page.locator('.database-list').getByRole('link', { name: 'orders' })).toBeVisible()
})

test('a changed file is said to have changed, a failed load copies nothing, and another kind of file is a source of its own', async ({
  page,
  request,
}) => {
  test.slow()
  const { share, exports } = createShare()
  writeFileSync(path.join(exports, 'orders_01.csv'), `${header}1,acme,10.5,2026-01-02\n`)
  writeFileSync(path.join(exports, 'returns_01.csv'), 'a,b\n1,2\n')
  writeFileSync(path.join(exports, 'returns_02.csv'), 'a,b\n3,4\n')
  writeFileSync(path.join(exports, 'stock_2026-12-28.csv'), 'a,b\n5,6\n')
  writeFileSync(path.join(exports, 'stock_2026-12-29.csv'), 'a,b\n7,8\n')
  await createOrders(request, share)
  const loaded = await request.post('/api/data-sources/orders/loads', { data: {} })
  expect(loaded.status(), await loaded.text()).toBe(200)

  // The file is written again with a row that cannot be read, and another arrives.
  writeFileSync(path.join(exports, 'orders_01.csv'), `${header}1,acme,ten and a half,2026-01-02\n`)
  writeFileSync(path.join(exports, 'orders_02.csv'), `${header}2,globex,20,2026-01-03\n`)

  await page.goto('/data-sources/sources/orders?tab=files')
  const listed = page.getByRole('table', { name: 'Files of the source' })
  await expect(listed.getByRole('row').filter({ hasText: 'orders_01.csv' })).toContainText('Changed')
  await expect(listed.getByRole('row').filter({ hasText: 'orders_02.csv' })).toContainText('New')
  await expect(page.getByText('The next incremental load copies 1 new file and 1 changed file.')).toBeVisible()

  await page.getByRole('button', { name: 'Load…' }).click()
  const loading = page.getByRole('dialog', { name: 'Load orders' })
  await loading.getByRole('button', { name: 'Load', exact: true }).click()
  await expect(loading.getByText('Load 2 failed, and copied nothing.')).toBeVisible()
  await expect(loading.getByText(/Line 2 of file orders_01\.csv was refused\. Column 'Amount':/)).toBeVisible()
  await loading.getByRole('button', { name: 'Done' }).click()

  // Nothing was copied: the files are as they were to the source, and the load is in the list as one that failed.
  await expect(page.locator('.freshness')).toContainText('The latest load failed')
  await expect(listed.getByRole('row').filter({ hasText: 'orders_02.csv' })).toContainText('New')
  const loads = page.getByRole('table', { name: 'Loads of the source' })
  await expect(loads.getByRole('row').nth(1)).toContainText('Failed')
  await expect(loads.getByRole('row').nth(1)).toContainText('Line 2 of file orders_01.csv was refused.')
  await page.getByRole('navigation', { name: 'Views of the source' }).getByRole('link', { name: 'Rows' }).click()
  await expect(page.getByRole('cell', { name: 'acme' })).toBeVisible()
  await expect(page.getByRole('cell', { name: 'globex' })).toHaveCount(0)

  // The other files of the directory are another kind, and are offered as a source of their own. A file is
  // read by one source, so a pattern that takes the orders too is not let through.
  await tree(page).getByRole('button', { name: 'New source of files' }).click()
  const making = page.getByRole('dialog', { name: 'New source of files' })
  await making.getByLabel('Directory', { exact: true }).selectOption('exports')
  await expect(making.getByLabel('File to look at')).toHaveValue('returns_01.csv')
  await expect(making.getByLabel('File to look at').getByRole('option')).toHaveText([
    'returns_01.csv',
    'returns_02.csv',
    'stock_2026-12-28.csv',
    'stock_2026-12-29.csv',
  ])
  await expect(making.getByLabel('Files of the source')).toHaveValue('returns_*.csv')
  await expect(making.getByLabel('Source ID')).toHaveValue('returns')

  // A date in the name of a file is one thing that changes from file to file, so it is one star in the pattern.
  await making.getByLabel('File to look at').selectOption('stock_2026-12-29.csv')
  await expect(making.getByLabel('Files of the source')).toHaveValue('stock_*.csv')
  await expect(making.getByLabel('Source ID')).toHaveValue('stock')
  await making.getByLabel('File to look at').selectOption('returns_01.csv')
  await making.getByLabel('Files of the source').fill('*.csv')
  await expect(making.getByRole('alert')).toContainText('orders_01.csv is read by source orders already.')
  await expect(making.getByRole('button', { name: 'Review' })).toBeDisabled()
  await making.getByLabel('Files of the source').fill('returns_*.csv')
  await making.getByRole('button', { name: 'Review' }).click()
  const make = page.getByRole('dialog', { name: 'Make source returns' })
  await make.getByRole('button', { name: 'Make source' }).click()
  await expect(page).toHaveURL(/\/data-sources\/sources\/returns$/)
  await expect(tree(page).getByRole('link', { name: 'orders', exact: true })).toBeVisible()
  await expect(tree(page).getByRole('link', { name: 'returns', exact: true })).toBeVisible()

  // A source is deleted whole, with its table, and its files stay where they are.
  await page.getByRole('button', { name: 'Delete source' }).click()
  const deleting = page.getByRole('dialog', { name: 'Delete source returns' })
  await expect(deleting.getByText(/Drop table ingest_returns\.returns/)).toBeVisible()
  await deleting.getByRole('button', { name: 'Delete source' }).click()
  await expect(deleting).toBeHidden()
  await expect(page).not.toHaveURL(/\/sources\/returns/)
  await expect(tree(page).getByRole('link', { name: 'returns', exact: true })).toHaveCount(0)
  await expect(tree(page).getByRole('link', { name: 'orders', exact: true })).toBeVisible()
})

test.describe('where the host limits which directories can be connected to', () => {
  /** The one directory the limit lists. */
  const limit = path.join(shares, 'limit')

  test.use({ hostSettings: { AbcDw__Directories__Allowed__0: limit } })

  test('the limit is named, and a directory outside it is refused with the reason', async ({ page }) => {
    const inside = path.join(limit, `share_${process.pid}_${Date.now().toString(36)}`)
    mkdirSync(inside, { recursive: true })

    await page.goto('/data-sources')
    const directories = page.locator('.connections-part').filter({ has: page.getByRole('heading', { name: 'Directories' }) })
    await expect(directories.getByText('This deployment limits connections to')).toBeVisible()
    await expect(directories.getByText(limit, { exact: true })).toBeVisible()
    await expect(directories.getByText('AbcDw:Directories:Allowed')).toBeVisible()

    await directories.getByRole('button', { name: 'New directory' }).click()
    const connecting = page.getByRole('dialog', { name: 'New directory' })
    await connecting.getByLabel('ID').fill('finance_share')
    await connecting.getByLabel('Directory').fill(shares)
    await connecting.getByRole('button', { name: 'Try' }).click()
    await expect(connecting.getByRole('alert')).toContainText('is not one this deployment lets be read')

    // Made all the same, it is refused: nothing outside the limit becomes a connection.
    await connecting.getByRole('button', { name: 'Review' }).click()
    const refusing = page.getByRole('dialog', { name: 'Create connection finance_share' })
    await expect(refusing.getByText('is not one this deployment lets be read')).toBeVisible()
    await refusing.getByRole('button', { name: 'Cancel' }).click()

    await connecting.getByLabel('Directory').fill(inside)
    await connecting.getByRole('button', { name: 'Try' }).click()
    await expect(connecting.getByText('The directory can be read. It holds 0 directories and 0 files.')).toBeVisible()
  })
})
