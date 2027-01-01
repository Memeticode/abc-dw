import { mkdirSync, readdirSync, utimesSync, writeFileSync } from 'node:fs'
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

test('a changed file is said to have changed, a file that cannot be read is rejected while the others load, and another kind of file is a source of its own', async ({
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

  // The files the load would copy are checked first: each is read whole, and what is wrong with one is listed.
  await page.getByRole('button', { name: 'Check files' }).click()
  await expect(
    page.getByText('Checked 2 files, and 1 file has problems, listed under the files.', { exact: false }),
  ).toBeVisible()
  await expect(listed.getByRole('row').filter({ hasText: 'orders_01.csv' })).toContainText('1 problem')
  await expect(listed.getByRole('row').filter({ hasText: 'orders_02.csv' })).toContainText('No problems')
  await expect(listed.getByRole('row').filter({ hasText: 'orders_02.csv' })).toContainText('1 row')
  const problems = page.getByRole('table', { name: 'Problems of orders_01.csv' })
  await expect(problems.getByRole('row').nth(1)).toContainText('2')
  await expect(problems.getByRole('row').nth(1)).toContainText("Column 'Amount':")

  await page.getByRole('button', { name: 'Load…' }).click()
  const loading = page.getByRole('dialog', { name: 'Load orders' })
  await loading.getByRole('button', { name: 'Load', exact: true }).click()
  await expect(loading.getByText('Load 2 is incomplete.')).toBeVisible()
  await expect(loading.getByText('Copied 1 file, which added 1 row. Rejected 1 file.')).toBeVisible()
  await expect(loading.getByText(/Line 2 of file orders_01\.csv was refused\. Column 'Amount':/)).toBeVisible()
  await loading.getByRole('button', { name: 'Done' }).click()

  // The new file was copied. The changed one was rejected: it is still changed, says which load rejected it,
  // and the source holds of it what it held before. The load is in the list as one that is incomplete.
  await expect(page.locator('.freshness')).toContainText('The latest load rejected 1 file')
  await expect(listed.getByRole('row').filter({ hasText: 'orders_02.csv' })).toContainText('Loaded')
  await expect(listed.getByRole('row').filter({ hasText: 'orders_01.csv' })).toContainText('Changed')
  await expect(listed.getByRole('row').filter({ hasText: 'orders_01.csv' })).toContainText('Rejected by load 2')
  await expect(page.getByText(/orders_01\.csv was rejected by load 2\. Line 2 of file orders_01\.csv was refused\./)).toBeVisible()
  const loads = page.getByRole('table', { name: 'Loads of the source' })
  await expect(loads.getByRole('row').nth(1)).toContainText('Incomplete')
  await expect(loads.getByRole('row').nth(1)).toContainText('Line 2 of file orders_01.csv was refused.')
  await page.getByRole('navigation', { name: 'Views of the source' }).getByRole('link', { name: 'Rows' }).click()
  await expect(page.getByRole('cell', { name: 'acme' })).toBeVisible()
  await expect(page.getByRole('cell', { name: 'globex' })).toBeVisible()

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

test('a source is given folders, and a load moves the files it copied and those it rejected to them', async ({ page, request }) => {
  test.slow()
  const { share, exports } = createShare()
  mkdirSync(path.join(share, 'archive'))
  mkdirSync(path.join(share, 'rejected'))

  // The files were written a while ago: a source with a folder leaves one that was just written for the next load.
  const aWhileAgo = new Date(Date.now() - 10 * 60 * 1000)
  const arrived = (name: string, text: string) => {
    writeFileSync(path.join(exports, name), text)
    utimesSync(path.join(exports, name), aWhileAgo, aWhileAgo)
  }
  arrived('orders_01.csv', `${header}1,acme,10.5,2026-01-02\n`)
  arrived('orders_02.csv', `${header}2,globex,twenty,2026-01-03\n`)
  await createOrders(request, share)

  // The folders are set on the Definition tab, where how the files are read is said, once the change is confirmed.
  await page.goto('/data-sources/sources/orders')
  await expect(page.getByText('Stays where it arrived')).toHaveCount(2)
  await page.getByRole('button', { name: 'Change folders…' }).click()
  const asking = page.getByRole('dialog', { name: 'Folders of orders' })
  await asking.getByLabel('Archive folder').fill('archive')
  await asking.getByLabel('Rejected folder').fill('exports')
  await asking.getByRole('button', { name: 'Review' }).click()
  const changing = page.getByRole('dialog', { name: 'Change the folders of orders' })

  // A folder that is where the files arrive is refused, and the form is still there to be put right.
  await expect(changing.getByText('The rejected folder is the directory the files arrive in.', { exact: false })).toBeVisible()
  await changing.getByRole('button', { name: 'Cancel' }).click()
  await asking.getByLabel('Rejected folder').fill('rejected')
  await asking.getByRole('button', { name: 'Review' }).click()
  await expect(changing.getByText('is moved to archive', { exact: false })).toBeVisible()
  await changing.getByRole('button', { name: 'Change folders' }).click()
  await expect(changing).toBeHidden()
  await expect(asking).toBeHidden()
  await expect(page.getByText('Is moved to archive')).toBeVisible()
  await expect(page.getByText('Is moved to rejected')).toBeVisible()

  // A load copies the file that reads and rejects the other, and neither is left where it arrived.
  await page.getByRole('navigation', { name: 'Views of the source' }).getByRole('link', { name: 'Files' }).click()
  await page.getByRole('button', { name: 'Load…' }).click()
  const loading = page.getByRole('dialog', { name: 'Load orders' })
  await loading.getByRole('button', { name: 'Load', exact: true }).click()
  await expect(loading.getByText('Load 1 is incomplete.')).toBeVisible()
  await expect(loading.getByText('is now in rejected', { exact: false })).toBeVisible()
  await loading.getByRole('button', { name: 'Done' }).click()
  expect(readdirSync(exports)).toEqual([])
  expect(readdirSync(path.join(share, 'archive'))).toEqual([expect.stringMatching(/^orders_01\.archived\.\d{8}-\d{6}\.csv$/)])
  // Beside the rejected file is a note of what is wrong with it.
  expect(readdirSync(path.join(share, 'rejected')).sort()).toEqual([
    expect.stringMatching(/^orders_02\.rejected\.\d{8}-\d{6}\.csv$/),
    expect.stringMatching(/^orders_02\.rejected\.\d{8}-\d{6}\.csv\.problems\.txt$/),
  ])

  // The file that was copied is listed with where it is now. The one that was rejected is no file of the source's directory any more.
  const listed = page.getByRole('table', { name: 'Files of the source' })
  await expect(listed.getByRole('row')).toHaveCount(2)
  await expect(listed.getByRole('row').nth(1)).toContainText('orders_01.csv')
  await expect(listed.getByRole('row').nth(1)).toContainText(/now archive\/orders_01\.archived\.\d{8}-\d{6}\.csv/)
  await expect(listed.getByRole('row').nth(1)).toContainText('Loaded')

  // A file that arrives now is left for the load after, since it may still be being written.
  writeFileSync(path.join(exports, 'orders_03.csv'), `${header}3,initech,30,2026-01-04\n`)
  await page.reload()
  await expect(listed.getByRole('row').filter({ hasText: 'orders_03.csv' })).toContainText('Arriving')
  await expect(page.getByText('1 file was written in the last minute and is left for the load after.', { exact: false })).toBeVisible()
})

test('a source whose directory names an environment variable reads the directory its value gives, and the variable says so', async ({
  page,
  request,
}) => {
  const { share, exports } = createShare()
  mkdirSync(path.join(share, 'later'))
  writeFileSync(path.join(exports, 'orders_01.csv'), `${header}1,acme,10.5,2026-01-02\n`)
  writeFileSync(path.join(share, 'later', 'orders_02.csv'), `${header}2,globex,20,2026-01-03\n`)
  const set = async (value: string) => {
    const answer = await request.put('/api/administration/environment/variables/landing', { data: { kind: 'Text', value } })
    expect(answer.status(), await answer.text()).toBe(200)
  }
  await set('exports')
  await created(request, '/api/directory-connections', { id: 'finance_share', path: share })
  await created(request, '/api/data-sources', {
    id: 'orders',
    connectionId: 'finance_share',
    directory: '{env:landing}',
    files: {
      pattern: 'orders_*.csv',
      columns: [
        { name: 'order_id', dataKind: 'Int64', isNullable: false, header: 'Order ID' },
        { name: 'customer', dataKind: 'String', header: 'Customer' },
        { name: 'amount', dataKind: 'Decimal', header: 'Amount' },
      ],
    },
  })

  // The source says its directory as it is written, and what that is now.
  await page.goto('/data-sources/sources/orders')
  const arriving = page.locator('dl.values div').filter({ hasText: 'Arrive in' })
  await expect(arriving).toContainText('{env:landing}')
  await expect(arriving).toContainText('now exports')
  await page.getByRole('navigation', { name: 'Views of the source' }).getByRole('link', { name: 'Files' }).click()
  const listed = page.getByRole('table', { name: 'Files of the source' })
  await expect(listed.getByRole('row').nth(1)).toContainText('orders_01.csv')

  // The variable says that the source names it, with a way to it, and cannot be removed while it does.
  await page.goto('/administration/environment')
  const variables = page.getByRole('table', { name: 'Environment variables', exact: true })
  const row = variables.getByRole('row').filter({ hasText: 'landing' })
  await expect(row).toContainText('A directory of orders')
  await expect(row.getByRole('button', { name: 'Remove variable landing' })).toBeDisabled()
  await expect(row.getByRole('link', { name: 'orders' })).toHaveAttribute('href', '/data-sources/sources/orders')

  // Given another value, the source reads the other directory.
  await set('later')
  await page.goto('/data-sources/sources/orders?tab=files')
  await expect(listed.getByRole('row').nth(1)).toContainText('orders_02.csv')
  await expect(listed.getByRole('row')).toHaveCount(2)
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
