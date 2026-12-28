import type { Locator, Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'
import { datedCallPerformance, put, seed } from './calls.ts'

// The period a report declares: whoever reads the report sets it above what the report shows,
// and the number and the table are narrowed by it together. Setting it keeps nothing: the
// report and its history stay as they were, and another showing of the report is not touched.

const period = (within: Page | Locator) => within.getByRole('group', { name: 'Call date' })
const total = (within: Page | Locator) => within.getByRole('figure', { name: 'Total calls' })
const countries = (within: Page | Locator) => within.getByRole('table', { name: 'Calls by geography', exact: true })
const states = (within: Page | Locator) => within.getByRole('table', { name: 'Calls by geography, level 2' })
const callsOf = (within: Page | Locator) => within.getByRole('table', { name: 'Calls by geography, level 3' })
const rows = (table: Locator) => table.locator(':scope > tbody > tr.report-row')

/** Picks two days of March 2026, or leaves one unpicked. Once both are picked and are a period, the report is narrowed by itself. */
async function pick(within: Page | Locator, from: number | null, through: number | null, month = '03') {
  const day = (of: number | null) => (of === null ? '' : `2026-${month}-${String(of).padStart(2, '0')}`)
  await period(within).getByLabel('From').fill(day(from))
  await period(within).getByLabel('Through').fill(day(through))
}

test('a period is set over a report, narrows its number and its table together, and is cleared, with nothing kept', async ({
  app,
  page,
  request,
}) => {
  test.slow()
  await seed(request, app.database)
  await put(request, '/api/reports/call-performance', { definition: datedCallPerformance() })
  const kept = async () =>
    (await (await request.get('/api/reports/call-performance')).text()) +
    (await (await request.get('/api/reports/call-performance/history')).text())
  const before = await kept()

  // The requests for pages, to tell how many a step takes.
  let pages = 0
  page.on('request', (sent) => {
    if (sent.url().endsWith('/api/reports/pages')) pages++
  })

  // Opened, the report shows every call, and offers its period above what it shows.
  await page.goto('/reports/view/call-performance')
  await expect(total(page)).toContainText('10')
  await expect(rows(countries(page))).toHaveText([/CA\s*5\s*1\s*20%/, /US\s*5\s*3\s*60%/])
  await expect(period(page).getByLabel('From')).toHaveValue('')
  await expect(period(page).getByRole('button')).toHaveCount(0)
  expect(pages).toBe(2)

  // The 2nd to the 6th of March, picked and nothing more: five calls, and the countries with what they have in those days.
  await pick(page, 2, 6)
  await expect(total(page)).toContainText('5')
  await expect(rows(countries(page))).toHaveText([/CA\s*1\s*1\s*100%/, /US\s*4\s*2\s*50%/])
  expect(pages).toBe(4)

  // The United States, then New Hampshire: both of its calls are hot, and they are half of the calls of the country in the period.
  await countries(page).getByRole('button', { name: 'Open US' }).click()
  await expect(rows(states(page))).toHaveText([/MA\s*2\s*0\s*0%\s*50%/, /NH\s*2\s*2\s*100%\s*50%/])
  expect(pages).toBe(5)
  await states(page).getByRole('button', { name: 'Open NH' }).click()
  await expect(rows(callsOf(page))).toHaveText([/4\s*Person of NH\s*hot/, /5\s*Person of NH\s*hot/])

  // Days that are no period yet, or are none, narrow nothing, and say so where they are picked with what is shown.
  // What was applied stays, with everything that is open, however long the days are left so.
  await pick(page, 2, null)
  await expect(period(page).getByRole('status')).toHaveText('Pick both days to narrow the report. Mar 2, 2026 to Mar 6, 2026 is shown.')
  await pick(page, 6, 2)
  await expect(period(page).getByRole('alert')).toHaveText('The period ends before it starts. Mar 2, 2026 to Mar 6, 2026 is shown.')
  await page.waitForTimeout(800)
  await expect(total(page)).toContainText('5')
  await expect(rows(callsOf(page))).toHaveCount(2)
  expect(pages).toBe(6)

  // One day: call 6, to Ontario. The table is read again from the top, with nothing open.
  await pick(page, 6, 6)
  await expect(period(page).getByRole('alert')).toHaveCount(0)
  await expect(period(page).getByRole('status')).toHaveCount(0)
  await expect(total(page).locator('.report-metric-value')).toHaveText('1')
  await expect(rows(countries(page))).toHaveText([/CA\s*1\s*1\s*100%/])
  await expect(states(page)).toHaveCount(0)
  await countries(page).getByRole('button', { name: 'Open CA' }).click()
  await expect(rows(states(page))).toHaveText([/ON\s*1\s*1\s*100%\s*100%/])

  // Days no call was placed on: the number is zero, and the table has no rows, which is no failure.
  await pick(page, 11, 12)
  await expect(total(page).locator('.report-metric-value')).toHaveText('0')
  await expect(page.getByRole('region', { name: 'Calls by geography' })).toContainText('There are no rows.')
  await expect(page.getByRole('alert')).toHaveCount(0)

  // Cleared, the ten calls are back, and the days are unpicked.
  await period(page).getByRole('button', { name: 'Clear' }).click()
  await expect(period(page).getByRole('button')).toHaveCount(0)
  await expect(period(page).getByLabel('From')).toHaveValue('')
  await expect(period(page).getByLabel('Through')).toHaveValue('')
  await expect(total(page)).toContainText('10')
  await expect(rows(countries(page))).toHaveText([/CA\s*5\s*1\s*20%/, /US\s*5\s*3\s*60%/])
  await countries(page).getByRole('button', { name: 'Open US' }).click()
  await expect(rows(states(page))).toHaveText([/MA\s*3\s*1\s*33\.33%\s*60%/, /NH\s*2\s*2\s*100%\s*40%/])

  // None of it went anywhere or kept anything: the address, the report, and its history are what they were.
  await expect(page).toHaveURL(/\/reports\/view\/call-performance$/)
  await expect(page.locator('.detail-header')).toContainText('revision 1')
  await expect(page.locator('.detail-header')).not.toContainText('unsaved changes')
  expect(await kept()).toBe(before)

  // A definition that is looked at before it is saved has the period too, set for that look alone.
  await page.getByRole('link', { name: 'Definition' }).click()
  await page.getByRole('button', { name: 'Preview' }).click()
  const preview = page.locator('.report-editor .report')
  await expect(total(preview)).toContainText('10')
  await pick(preview, 2, 6)
  await expect(total(preview)).toContainText('5')
  await expect(rows(countries(preview))).toHaveText([/CA\s*1\s*1\s*100%/, /US\s*4\s*2\s*50%/])
  await page.getByRole('link', { name: 'Report', exact: true }).click()
  await expect(total(page)).toContainText('10')
  await expect(period(page).getByLabel('Through')).toHaveValue('')
  expect(await kept()).toBe(before)
})

test('each showing of a report has its own period, an answer that comes late is not shown, and rows are read a page at a time under it', async ({
  app,
  context,
  page,
  request,
}) => {
  test.slow()
  await seed(request, app.database)
  await put(request, '/api/reports/call-performance', { definition: datedCallPerformance() })

  // Fifty-five more calls to Ontario, all on the 1st of April: more than a level shows at once.
  sql(
    readEnvironment(),
    `INSERT INTO reference.call SELECT 100 + n, 'cold', 5, DATE '2026-04-01', 3 FROM generate_series(1, 55) AS n`,
    app.database,
  )

  // Two showings of the same report, side by side.
  const other = await context.newPage()
  await page.goto('/reports/view/call-performance')
  await other.goto('/reports/view/call-performance')
  await expect(total(page)).toContainText('65')
  await expect(total(other)).toContainText('65')

  // The answer to the first period asked for is held back, as a slow one would be.
  let release: () => void = () => undefined
  const held = new Promise<void>((resolve) => (release = resolve))
  let wasHeld = false
  await page.route('**/api/reports/pages', async (route) => {
    const asked = route.request().postDataJSON()
    if (asked.query === 'overview' && asked.values?.period?.through === '2026-03-06' && asked.values.period.from === '2026-03-02') {
      wasHeld = true
      await held
    }

    await route.continue()
  })

  await pick(page, 2, 6)
  await expect(rows(countries(page))).toHaveText([/CA\s*1\s*1\s*100%/, /US\s*4\s*2\s*50%/])
  await expect(total(page).getByRole('status')).toHaveText('…')
  expect(wasHeld).toBe(true)

  // Another period is picked before the first was answered. What is shown is of the second, also once the first arrives.
  await pick(page, 6, 6)
  await expect(total(page).locator('.report-metric-value')).toHaveText('1')
  release()
  await page.waitForTimeout(500)
  await expect(total(page).locator('.report-metric-value')).toHaveText('1')
  await expect(period(page).getByLabel('From')).toHaveValue('2026-03-06')
  await expect(rows(countries(page))).toHaveText([/CA\s*1\s*1\s*100%/])

  // The other showing was never touched.
  await expect(total(other)).toContainText('65')
  await expect(period(other).getByLabel('From')).toHaveValue('')
  await expect(rows(countries(other))).toHaveText([/CA\s*60\s*1\s*1\.67%/, /US\s*5\s*3\s*60%/])
  await other.close()

  // The 1st of April: the fifty-five calls, read fifty at a time under the period.
  await pick(page, 1, 1, '04')
  await expect(total(page).locator('.report-metric-value')).toHaveText('55')
  await countries(page).getByRole('button', { name: 'Open CA' }).click()
  await states(page).getByRole('button', { name: 'Open ON' }).click()
  await expect(rows(callsOf(page))).toHaveCount(50)
  await page.getByRole('button', { name: 'Show more rows' }).click()
  await expect(rows(callsOf(page))).toHaveCount(55)
  await expect(page.getByRole('button', { name: 'Show more rows' })).toHaveCount(0)

  // Another period starts the table over: nothing that was open or read further stays.
  await pick(page, 1, 31)
  await expect(total(page).locator('.report-metric-value')).toHaveText('10')
  await expect(states(page)).toHaveCount(0)
  await expect(rows(countries(page))).toHaveText([/CA\s*5\s*1\s*20%/, /US\s*5\s*3\s*60%/])

  // On a narrow screen, with the list of reports folded away as it is there, and on a wide one, the period is all
  // there to be used, and what it gives can be read. Narrower than this the application itself cuts off what it shows.
  for (const width of [400, 1600]) {
    await page.setViewportSize({ width, height: 900 })
    await page.getByRole('button', { name: width < 600 ? 'Collapse the list' : 'Expand the list' }).click()
    await pick(page, 2, 6)
    await expect(total(page).locator('.report-metric-value')).toHaveText('5')
    await expect(rows(countries(page))).toHaveText([/CA\s*1\s*1\s*100%/, /US\s*4\s*2\s*50%/])
    for (const control of [
      period(page).getByLabel('From'),
      period(page).getByLabel('Through'),
      period(page).getByRole('button', { name: 'Clear' }),
    ]) {
      await control.scrollIntoViewIfNeeded()
      const box = (await control.boundingBox())!
      expect(box.x).toBeGreaterThanOrEqual(0)
      expect(box.x + box.width).toBeLessThanOrEqual(width)
    }

    // The number is on the screen whole, and the table is in a place of its own that is, in which it is moved sideways where it is wider.
    for (const shown of [total(page), page.locator('.report-table-rows')]) {
      await shown.scrollIntoViewIfNeeded()
      const box = (await shown.boundingBox())!
      expect(box.x + box.width).toBeLessThanOrEqual(width)
    }

    await period(page).getByRole('button', { name: 'Clear' }).click()
    await expect(total(page).locator('.report-metric-value')).toHaveText('65')
  }
})
