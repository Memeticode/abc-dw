import type { Locator, Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'
import { put } from './calls.ts'
import { cases, customerSales, expected, seedSales } from './sales.ts'

// A report of version 3: whoever reads it chooses products beside its period, and each query
// is narrowed along the path its binding says. One control narrows the whole first table and
// only the open orders of the second. What is shown is set against the rows the cases of the
// core's tests give, cell for cell.

const product = (within: Page | Locator) => within.getByRole('group', { name: 'Product' })
const period = (within: Page | Locator) => within.getByRole('group', { name: 'Order date' })
const revenue = (within: Page | Locator) => within.getByRole('figure', { name: 'Revenue' })
const sales = (within: Page | Locator) => within.getByRole('table', { name: 'Sales', exact: true })
const ordersOf = (within: Page | Locator) => within.getByRole('table', { name: 'Sales, level 2' })
const linesOf = (within: Page | Locator) => within.getByRole('table', { name: 'Sales, level 3' })
const open = (within: Page | Locator) => within.getByRole('table', { name: 'Open orders', exact: true })
const openOrdersOf = (within: Page | Locator) => within.getByRole('table', { name: 'Open orders, level 2' })
const rows = (table: Locator) => table.locator(':scope > tbody > tr.report-row')
const field = (within: Page | Locator) => product(within).getByRole('combobox')
const listed = (within: Page | Locator) => product(within).getByRole('option')
const chosen = (within: Page | Locator) => product(within).getByRole('list', { name: 'Chosen' }).getByRole('listitem')

/** A number as a report shows one, and nothing as it shows nothing. */
const shown = (value: number | null) => (value === null ? '—' : new Intl.NumberFormat('en-US', { maximumFractionDigits: 10 }).format(value))

/** Sets the rows of a level against rows of numbers, cell for cell. */
async function expectRows(table: Locator, numbers: (number | null)[][]) {
  await expect(rows(table)).toHaveCount(numbers.length)
  for (const [at, row] of numbers.entries()) {
    await expect(rows(table).nth(at).locator(':scope > td:not(.report-opener)')).toHaveText(row.map(shown))
  }
}

/** The rows of the customers a case gives, as the first table shows them. */
const customersOf = (caseId: string) => expected(caseId).customerRows

/** The same rows as the second table shows them: the customer, how many open orders it has, and what they come to. */
const openOf = (caseId: string) => customersOf(caseId).map((row) => [row[0], row[4], row[5]])

/**
 * The orders a customer opens into on a branch of a case, each with how many lines it has
 * left and what they come to, and those lines: worked out from the rows of the file and
 * from what the file says the branch opens into.
 */
function reached(caseId: string, branch: string, customer: number) {
  const { data } = cases()
  const amount = new Map<number, number>(data.lines.map((line: { id: number; amount: number }) => [line.id, line.amount]))
  const own = new Set<number>(data.orders.filter((order: { customer: number }) => order.customer === customer).map((order: { id: number }) => order.id))
  return Object.entries(expected(caseId).expansions[branch])
    .filter(([order]) => own.has(Number(order)))
    .map(([order, lines]) => ({
      order: [Number(order), lines.length, lines.length === 0 ? null : lines.reduce((sum, line) => sum + amount.get(line)!, 0)],
      lines: lines.map((line) => [line, amount.get(line)!]),
    }))
}

/** Opens the list of the products, and chooses what is listed under a name or takes it out again. The list stays open. */
async function choose(within: Page | Locator, name: string) {
  await field(within).click()
  await listed(within).filter({ hasText: name }).click()
}

test('products are chosen over a report, narrow each query along the path its binding says, and are cleared, with nothing kept', async ({
  app,
  page,
  request,
}) => {
  test.slow()
  await seedSales(request, app.database)
  await put(request, '/api/reports/customer-sales', { definition: customerSales() })
  const kept = async () =>
    (await (await request.get('/api/reports/customer-sales')).text()) + (await (await request.get('/api/reports/customer-sales/history')).text())
  const before = await kept()

  // The requests for pages, to tell which elements a step reads again.
  let pages = 0
  page.on('request', (sent) => {
    if (sent.url().endsWith('/api/reports/pages')) pages++
  })

  // Opened, the report shows every customer, and offers a control for each of its parameters above what it shows.
  await page.goto('/reports/view/customer-sales')
  await expect(revenue(page).locator('.report-metric-value')).toHaveText('1,400')
  await expectRows(sales(page), customersOf('baseline'))
  await expectRows(open(page), openOf('baseline'))
  await expect(product(page)).toBeVisible()
  await expect(period(page)).toBeVisible()
  await expect(chosen(page)).toHaveCount(0)
  await expect(product(page).getByRole('button', { name: 'Clear' })).toHaveCount(0)
  expect(pages).toBe(3)

  // The field lists what can be chosen: each product by what stands for it, with its key beside it, in the order of the names.
  await field(page).click()
  await expect(listed(page)).toHaveText([/^\s*Gadget\s*G\s*$/, /^\s*Gizmo\s*X\s*$/, /^\s*Widget\s*W\s*$/])
  await expect(listed(page).last()).toHaveAttribute('aria-selected', 'false')

  // The widget, chosen and nothing more. The first table is narrowed along the orders, and leaves out who bought none.
  // The second is narrowed along the open orders alone, and leaves every customer in. The number is of a query the
  // product is not bound to: it stays, and is not read again.
  await listed(page).filter({ hasText: 'Widget' }).click()
  await expect(chosen(page)).toHaveText(['Widget'])
  await expect(listed(page).filter({ hasText: 'Widget' })).toHaveAttribute('aria-selected', 'true')
  await field(page).press('Escape')
  await expect(listed(page)).toHaveCount(0)
  await expectRows(sales(page), customersOf('base-required'))
  await expectRows(open(page), openOf('local-open'))
  await expect(revenue(page).locator('.report-metric-value')).toHaveText('1,400')
  expect(pages).toBe(5)

  // A row opens under what is chosen: the orders a customer has left, and the lines each has left.
  const [ofAlice] = reached('base-required', 'orders', 1)
  await sales(page).getByRole('button', { name: 'Open 1', exact: true }).click()
  await expectRows(ordersOf(page), [ofAlice.order])
  await ordersOf(page).getByRole('button', { name: `Open ${ofAlice.order[0]}`, exact: true }).click()
  await expectRows(linesOf(page), ofAlice.lines)

  // In the second table the open orders of a customer are those with such a line.
  const [openOfAlice] = reached('local-open', 'open-orders', 1)
  await open(page).getByRole('button', { name: 'Open 1', exact: true }).click()
  await expectRows(openOrdersOf(page), [openOfAlice.order])

  // One more product: either of them. Both tables are read again from the top, with nothing open.
  await choose(page, 'Gadget')
  await expect(chosen(page)).toHaveText(['Widget', 'Gadget'])
  await field(page).press('Escape')
  await expectRows(sales(page), customersOf('multiple-values'))
  await expect(ordersOf(page)).toHaveCount(0)
  await expect(openOrdersOf(page)).toHaveCount(0)

  // One is taken out again where it stands among those chosen: the gadget alone is what Alice and Charlie bought.
  await product(page).getByRole('button', { name: 'Take out Widget' }).click()
  await expect(chosen(page)).toHaveText(['Gadget'])
  await expect(rows(sales(page)).locator(':scope > td:nth-child(2)')).toHaveText(['1', '3'])

  // Both controls at once: the orders of December with a widget are Bob's alone.
  await product(page).getByRole('button', { name: 'Clear' }).click()
  await expect(chosen(page)).toHaveCount(0)
  await expectRows(sales(page), customersOf('baseline'))
  await choose(page, 'Widget')
  await field(page).press('Escape')
  await period(page).getByLabel('From').fill('2026-12-01')
  await period(page).getByLabel('Through').fill('2026-12-31')
  await expectRows(sales(page), customersOf('same-order'))
  await expectRows(open(page), openOf('local-open'))

  // Cleared, each by its own control, everything is back.
  await period(page).getByRole('button', { name: 'Clear' }).click()
  await expectRows(sales(page), customersOf('base-required'))
  await product(page).getByRole('button', { name: 'Clear' }).click()
  await expectRows(sales(page), customersOf('baseline'))
  await expectRows(open(page), openOf('baseline'))
  await expect(product(page).getByRole('button', { name: 'Clear' })).toHaveCount(0)
  await expect(page.getByRole('alert')).toHaveCount(0)

  // None of it went anywhere or kept anything: the address, the report, and its history are what they were.
  await expect(page).toHaveURL(/\/reports\/view\/customer-sales$/)
  await expect(page.locator('.detail-header')).toContainText('revision 1')
  expect(await kept()).toBe(before)
})

test('what can be chosen is read a page at a time and found by typing, and an answer that comes late is not shown', async ({
  app,
  page,
  request,
}) => {
  test.slow()
  await seedSales(request, app.database)
  await put(request, '/api/reports/customer-sales', { definition: customerSales() })

  // A hundred and twenty parts more: more than the list reads at once.
  sql(
    readEnvironment(),
    `INSERT INTO reference.product SELECT 'P' || lpad(n::text, 3, '0'), 'Part ' || lpad(n::text, 3, '0') FROM generate_series(1, 120) AS n`,
    app.database,
  )

  // What is asked of the options, to tell how often typing asks.
  const asked: (string | undefined)[] = []
  page.on('request', (sent) => {
    if (sent.url().endsWith('/api/reports/options')) asked.push(sent.postDataJSON().search)
  })

  await page.goto('/reports/view/customer-sales')
  await expectRows(sales(page), customersOf('baseline'))
  expect(asked).toEqual([])

  // Fifty at a time, in the order of the names, and more where there are more.
  await field(page).click()
  await expect(listed(page)).toHaveCount(50)
  await expect(listed(page).first()).toHaveText(/Gadget/)
  await expect(listed(page).nth(2)).toHaveText(/Part 001\s*P001/)
  await product(page).getByRole('button', { name: 'Show more' }).click()
  await expect(listed(page)).toHaveCount(100)
  await product(page).getByRole('button', { name: 'Show more' }).click()
  await expect(listed(page)).toHaveCount(123)
  await expect(listed(page).last()).toHaveText(/Widget/)
  await expect(product(page).getByRole('button', { name: 'Show more' })).toHaveCount(0)
  expect(asked).toEqual([undefined, undefined, undefined])

  // Typing finds by the name or by the key, whatever its capitals, and asks once it has paused.
  await field(page).fill('part 11')
  await expect(listed(page)).toHaveText([...Array(10).keys()].map((n) => new RegExp(`Part 11${n}\\s*P11${n}`)))
  await field(page).fill('P00')
  await expect(listed(page)).toHaveCount(9)
  await field(page).fill('zzz')
  await expect(product(page).getByRole('listbox')).toContainText('Nothing has that in its name.')
  await field(page).fill('GAD')
  await expect(listed(page)).toHaveText([/Gadget\s*G/])
  expect(asked.slice(3)).toEqual(['part 11', 'P00', 'zzz', 'GAD'])

  // The keys choose as a click does: down to the option, Enter to choose it, Escape to close the list.
  await field(page).press('Enter')
  await expect(chosen(page)).toHaveText(['Gadget'])
  await field(page).press('Escape')
  await expect(product(page).getByRole('listbox')).toHaveCount(0)
  await expect(field(page)).toHaveValue('')
  await expect(rows(sales(page)).locator(':scope > td:nth-child(2)')).toHaveText(['1', '3'])
  await product(page).getByRole('button', { name: 'Clear' }).click()
  await expectRows(sales(page), customersOf('baseline'))

  // The answer to the first selection asked for is held back, as a slow one would be.
  let release: () => void = () => undefined
  const held = new Promise<void>((resolve) => (release = resolve))
  let wasHeld = false
  await page.route('**/api/reports/pages', async (route) => {
    const sent = route.request().postDataJSON()
    if (sent.query === 'sales' && JSON.stringify(sent.values?.product) === '["W"]') {
      wasHeld = true
      await held
    }

    await route.continue()
  })

  await field(page).fill('widget')
  await listed(page).filter({ hasText: 'Widget' }).click()
  await expect.poll(() => wasHeld).toBe(true)
  await expectRows(open(page), openOf('local-open'))

  // Another product is chosen before the first was answered. What is shown is of both, also once the first answer arrives.
  await field(page).fill('gadget')
  await listed(page).filter({ hasText: 'Gadget' }).click()
  await field(page).press('Escape')
  await expectRows(sales(page), customersOf('multiple-values'))
  release()
  await page.waitForTimeout(500)
  await expectRows(sales(page), customersOf('multiple-values'))
  await expect(chosen(page)).toHaveText(['Widget', 'Gadget'])
  await page.unroute('**/api/reports/pages')

  // On a narrow screen and on a wide one, the control is all there to be used, and its list is on the screen.
  for (const width of [400, 1600]) {
    await page.setViewportSize({ width, height: 900 })
    await page.getByRole('button', { name: width < 600 ? 'Collapse the list' : 'Expand the list' }).click()
    await field(page).click()
    await expect(listed(page).first()).toBeVisible()
    for (const control of [field(page), product(page).getByRole('listbox'), product(page).getByRole('button', { name: 'Clear' })]) {
      await control.scrollIntoViewIfNeeded()
      const box = (await control.boundingBox())!
      expect(box.x).toBeGreaterThanOrEqual(0)
      expect(box.x + box.width).toBeLessThanOrEqual(width)
    }

    await field(page).press('Escape')
  }

  // Products the consumer may not read are not listed, and the list says why in place of them. Nor is a table read
  // that they narrow: taking one out reads it again, and it says why in its place.
  sql(readEnvironment(), 'REVOKE SELECT ON reference.product FROM abcdw_consumer', app.database)
  await field(page).click()
  await expect(product(page).getByRole('listbox').getByRole('alert')).toContainText('not found in the data')
  await expect(listed(page)).toHaveCount(0)
  await field(page).press('Escape')
  await product(page).getByRole('button', { name: 'Take out Gadget' }).click()
  await expect(page.getByRole('region', { name: 'Sales', exact: true }).getByRole('alert')).toContainText('not found in the data')
})

test('the path of a binding is changed and nothing else, and the product that is chosen narrows what the new path says', async ({
  app,
  page,
  request,
}) => {
  test.slow()
  await seedSales(request, app.database)
  const written = page.getByLabel('Definition')
  const preview = page.locator('.report-editor .report')
  const look = async (definition: Record<string, any>) => {
    await written.fill(JSON.stringify(definition, null, 2))
    await page.getByRole('button', { name: 'Preview' }).click()
  }

  // The report as the core's tests keep it, looked at before anything is saved: the product is bound along the orders.
  await page.goto('/reports/new')
  await look(customerSales())
  await expectRows(sales(preview), customersOf('baseline'))
  await choose(preview, 'Widget')
  await field(preview).press('Escape')
  await expectRows(sales(preview), customersOf('base-required'))

  // Every calculation that is shown is of the rows reached along that path: the orders with such a line, and those lines.
  for (const each of reached('base-required', 'orders', 1)) {
    await sales(preview).getByRole('button', { name: 'Open 1', exact: true }).click()
    await expectRows(ordersOf(preview), reached('base-required', 'orders', 1).map((one) => one.order))
    await ordersOf(preview).getByRole('button', { name: `Open ${each.order[0]}`, exact: true }).click()
    await expectRows(linesOf(preview), each.lines)
    await sales(preview).getByRole('button', { name: 'Close 1', exact: true }).click()
  }

  // The path of that one binding is changed, and nothing else: the product is bound along the open orders.
  const alongOpenOrders = customerSales()
  expect(alongOpenOrders.parameters[0].bindings[0]).toEqual({ query: 'sales', path: 'orders.lines.product', requireMatch: true })
  alongOpenOrders.parameters[0].bindings[0].path = 'open-orders.lines.product'
  await look(alongOpenOrders)

  // What was chosen is still chosen, and narrows what the new path says: the open orders alone, and the customers who
  // have one left. The orders themselves are as they are, with every line.
  await expect(chosen(preview)).toHaveText(['Widget'])
  await expectRows(sales(preview), customersOf('local-open-required'))
  const orders = reached('local-open-required', 'orders', 1)
  await sales(preview).getByRole('button', { name: 'Open 1', exact: true }).click()
  await expectRows(ordersOf(preview), orders.map((one) => one.order))
  await ordersOf(preview).getByRole('button', { name: `Open ${orders[0].order[0]}`, exact: true }).click()
  await expectRows(linesOf(preview), orders[0].lines)

  // Cleared, every customer is back. Chosen again, it narrows as the binding says now.
  await product(preview).getByRole('button', { name: 'Clear' }).click()
  await expect(chosen(preview)).toHaveCount(0)
  await expectRows(sales(preview), customersOf('baseline'))
  await choose(preview, 'Widget')
  await field(preview).press('Escape')
  await expectRows(sales(preview), customersOf('local-open-required'))

  // And back along the orders, the same product narrows the whole hierarchy again.
  await look(customerSales())
  await expect(chosen(preview)).toHaveText(['Widget'])
  await expectRows(sales(preview), customersOf('base-required'))

  // Nothing was saved, and nothing that was chosen is in what is written.
  await expect(written).not.toHaveValue(/"W"/)
  expect(await (await request.get('/api/reports')).json()).toEqual([])
})
