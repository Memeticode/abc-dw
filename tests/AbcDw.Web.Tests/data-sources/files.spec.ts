import { mkdirSync, writeFileSync } from 'node:fs'
import os from 'node:os'
import path from 'node:path'
import type { APIRequestContext, Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { runDir } from '../support/environment.ts'

// Directories and files: a connection to a directory is made under Connections, a directory
// under it is made a source from the tree, its files are registered as a dataset with the
// columns that are chosen for it, and the dataset is loaded and read on its own page.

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

/** A connection `finance_share`, a source `exports` that is its directory of that name, and the dataset `orders` of its orders files. */
async function registerOrders(request: APIRequestContext, share: string) {
  await created(request, '/api/directory-connections', { id: 'finance_share', path: share })
  await created(request, '/api/data-sources', { id: 'exports', connectionId: 'finance_share', directory: 'exports' })
  await created(request, '/api/data-sources/exports/file-datasets', {
    id: 'orders',
    pattern: 'orders_*.csv',
    columns: [
      { name: 'order_id', dataKind: 'Int64', isNullable: false, header: 'Order ID' },
      { name: 'customer', dataKind: 'String', header: 'Customer' },
      { name: 'amount', dataKind: 'Decimal', header: 'Amount' },
    ],
  })
}

test('a directory is connected to, made a source, and its files are registered, loaded, and read', async ({ page }) => {
  test.slow()
  const { share, exports } = createShare()
  writeFileSync(path.join(exports, 'orders_01.csv'), `${header}1,acme,10.5,2026-01-02\n2,globex,20,2026-01-03\n`)
  writeFileSync(path.join(exports, 'orders_02.csv'), `${header}3,initech,30,2026-01-04\n`)

  // A connection to a directory is made under Connections, and making it is what lets the directory be read.
  await page.goto('/data-sources')
  await expect(tree(page).getByRole('heading')).toHaveText(['Connections', 'Databases', 'Directories'])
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

  // The tree has it under Directories, with the directories in it that are no source yet, in grey.
  await tree(page).getByRole('button', { name: 'Show the sources and directories of finance_share' }).click()
  await expect(tree(page).getByRole('button', { name: /^exports/ })).toHaveAttribute(
    'title',
    'exports, a directory that is not a source yet',
  )
  await tree(page).getByRole('button', { name: 'Add the directory exports as a source' }).click()
  const creating = page.getByRole('dialog', { name: 'New source' })
  await expect(creating.getByLabel('Reads from')).toHaveValue('directory:finance_share')
  await expect(creating.getByLabel('Directory')).toHaveValue('exports')
  await creating.getByLabel('ID', { exact: true }).fill('exports')
  await creating.getByRole('button', { name: 'Create source' }).click()
  await expect(page.getByRole('heading', { level: 2, name: 'exports' })).toBeVisible()
  await expect(page.locator('.detail-title').getByText('Readable')).toBeVisible()
  await expect(page.getByRole('navigation', { name: 'Views of the source' }).getByRole('link')).toHaveText([
    'Datasets',
    'Dependencies',
    'History',
  ])

  // Its files are listed, and one of them opens the form with the pattern that takes those like it.
  const files = page.getByRole('table', { name: 'Files in the directory' })
  await expect(files.getByRole('row')).toHaveCount(3)
  await files.getByRole('button', { name: 'Register orders_01.csv' }).click()
  const registering = page.getByRole('dialog', { name: 'Register files of exports' })
  await expect(registering.getByLabel('Files of the dataset')).toHaveValue('orders_*.csv')
  await expect(registering.getByText('It takes 2 files now: orders_01.csv, orders_02.csv.')).toBeVisible()
  await expect(registering.getByLabel('Dataset ID')).toHaveValue('orders')

  // The file is shown as it is read: its columns, a name and a kind proposed for each, and its first values.
  const columns = registering.getByRole('table', { name: 'Columns of orders_01.csv' })
  await expect(columns.getByRole('row')).toHaveCount(5)
  await expect(columns.getByLabel('Name of Order ID in the dataset')).toHaveValue('order_id')
  await expect(columns.getByLabel('Kind of value of Order ID')).toHaveValue('Int64')
  await expect(columns.getByLabel('Kind of value of Amount')).toHaveValue('Decimal')
  await expect(columns.getByLabel('Kind of value of Ordered On')).toHaveValue('Date')
  await expect(columns.getByRole('row').filter({ hasText: 'Customer' })).toContainText('acme · globex')

  // A column is left out, another given another name, and the dataset is registered once that is confirmed.
  await columns.getByLabel('Ordered On is a column of the dataset').uncheck()
  await columns.getByLabel('Name of Customer in the dataset').fill('customer_name')
  await columns.getByLabel('Order ID allows null').uncheck()
  await registering.getByRole('button', { name: 'Review' }).click()
  const register = page.getByRole('dialog', { name: 'Register dataset orders' })
  await expect(register.getByText(/Create table ingest_exports\.orders with columns/)).toBeVisible()
  await register.getByRole('button', { name: 'Register dataset' }).click()
  await expect(register).toBeHidden()

  // Its page says that nothing has been copied yet, and what its columns are.
  await expect(page).toHaveURL(/\/data-sources\/sources\/exports\/datasets\/orders$/)
  await expect(page.getByRole('heading', { level: 2, name: 'orders' })).toBeVisible()
  await expect(page.locator('.freshness')).toHaveText('Not loaded yet')
  await expect(page.getByText('Added by AbcDw: the name of the file the row was copied from.')).toBeVisible()
  await expect(page.getByRole('table', { name: 'Where each column is found in a file' }).getByRole('row')).toHaveText([
    /Column/,
    /order_id\s*Order ID/,
    /customer_name\s*Customer/,
    /amount\s*Amount/,
  ])

  // Load… copies the files, and says what it did.
  await page.getByRole('button', { name: 'Load…' }).click()
  const loading = page.getByRole('dialog', { name: 'Load dataset orders' })
  await expect(loading.getByText('The next incremental load copies 2 new files.')).toBeVisible()
  await loading.getByLabel('Why').fill('First load')
  await loading.getByRole('button', { name: 'Load', exact: true }).click()
  await expect(loading.getByText('Load 1 succeeded. Copied 2 files, which added 3 rows.')).toBeVisible()
  await loading.getByRole('button', { name: 'Done' }).click()
  await expect(page.locator('.freshness')).toContainText('Copied')
  await expect(page.locator('.freshness')).toContainText('2 files · 3 rows')

  // Files has each file with what it is to the dataset, and the loads under them.
  const views = page.getByRole('navigation', { name: 'Views of the dataset' })
  await expect(views.getByRole('link')).toHaveText(['Definition', 'Rows', 'Files', 'Dependencies', 'History'])
  await views.getByRole('link', { name: 'Files' }).click()
  const listed = page.getByRole('table', { name: 'Files of the dataset' })
  await expect(listed.getByRole('row').filter({ hasText: 'orders_01.csv' })).toContainText('Loaded')
  await expect(listed.getByRole('row').filter({ hasText: 'orders_02.csv' })).toContainText('Loaded')
  await expect(page.getByText('An incremental load would copy nothing')).toBeVisible()
  const loads = page.getByRole('table', { name: 'Loads of the dataset' })
  await expect(loads.getByRole('row').nth(1)).toContainText('Copied 2 files, which added 3 rows.')
  await expect(loads.getByRole('row').nth(1)).toContainText('Why: First load')

  // And its rows are read as those of any dataset are, each with the file it came from.
  await views.getByRole('link', { name: 'Rows' }).click()
  await expect(page.getByRole('cell', { name: 'initech' })).toBeVisible()
  await expect(page.getByRole('cell', { name: 'orders_02.csv' })).toBeVisible()
  await expect(tree(page).getByRole('link', { name: 'orders', exact: true })).toBeVisible()
})

test('a file that has changed is said to have, and a load that fails says which file and line and copies nothing', async ({
  page,
  request,
}) => {
  const { share, exports } = createShare()
  writeFileSync(path.join(exports, 'orders_01.csv'), `${header}1,acme,10.5,2026-01-02\n`)
  writeFileSync(path.join(exports, 'returns_01.csv'), 'a,b\n1,2\n')
  writeFileSync(path.join(exports, 'returns_02.csv'), 'a,b\n3,4\n')
  await registerOrders(request, share)
  const loaded = await request.post('/api/data-sources/exports/datasets/orders/loads', { data: {} })
  expect(loaded.status(), await loaded.text()).toBe(200)

  // The file is written again with a row that cannot be read, and another arrives.
  writeFileSync(path.join(exports, 'orders_01.csv'), `${header}1,acme,ten and a half,2026-01-02\n`)
  writeFileSync(path.join(exports, 'orders_02.csv'), `${header}2,globex,20,2026-01-03\n`)

  await page.goto('/data-sources/sources/exports/datasets/orders?tab=files')
  const listed = page.getByRole('table', { name: 'Files of the dataset' })
  await expect(listed.getByRole('row').filter({ hasText: 'orders_01.csv' })).toContainText('Changed')
  await expect(listed.getByRole('row').filter({ hasText: 'orders_02.csv' })).toContainText('New')
  await expect(page.getByText('The next incremental load copies 1 new file and 1 changed file.')).toBeVisible()

  await page.getByRole('button', { name: 'Load…' }).click()
  const loading = page.getByRole('dialog', { name: 'Load dataset orders' })
  await loading.getByRole('button', { name: 'Load', exact: true }).click()
  await expect(loading.getByText('Load 2 failed, and copied nothing.')).toBeVisible()
  await expect(loading.getByText(/Line 2 of file orders_01\.csv was refused\. Column 'Amount':/)).toBeVisible()
  await loading.getByRole('button', { name: 'Done' }).click()

  // Nothing was copied: the files are as they were to the dataset, and the load is in the list as one that failed.
  await expect(page.locator('.freshness')).toContainText('The latest load failed')
  await expect(listed.getByRole('row').filter({ hasText: 'orders_02.csv' })).toContainText('New')
  const loads = page.getByRole('table', { name: 'Loads of the dataset' })
  await expect(loads.getByRole('row').nth(1)).toContainText('Failed')
  await expect(loads.getByRole('row').nth(1)).toContainText('Line 2 of file orders_01.csv was refused.')
  await page.getByRole('navigation', { name: 'Views of the dataset' }).getByRole('link', { name: 'Rows' }).click()
  await expect(page.getByRole('cell', { name: 'acme' })).toBeVisible()
  await expect(page.getByRole('cell', { name: 'globex' })).toHaveCount(0)

  // The tree shows the files no dataset takes under the source, those that differ only in their digits as one line.
  await tree(page).getByRole('button', { name: 'Show the files of exports that are not registered' }).click()
  const returns = tree(page).getByRole('button', { name: /^returns_\*\.csv/ })
  await expect(returns).toContainText('2 files')
  await returns.click()
  const registering = page.getByRole('dialog', { name: 'Register files of exports' })
  await expect(registering.getByLabel('Files of the dataset')).toHaveValue('returns_*.csv')
  await expect(registering.getByLabel('Dataset ID')).toHaveValue('returns')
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
