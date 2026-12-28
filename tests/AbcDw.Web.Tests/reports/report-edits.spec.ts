import type { APIRequestContext, Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { administrator } from '../support/environment.ts'
import { callPerformance, put, seed } from './calls.ts'

// What keeps a report from being changed or read by mistake: what is written of one report is
// saved only as that report and from the revision it was written from, what is written and not
// saved stays written until it is saved or let go, and a report that was saved again is no
// longer read from the revision that was opened.

const reports = (page: Page) => page.getByRole('complementary', { name: 'Reports' })
const features = (page: Page) => page.getByRole('navigation', { name: 'Features' })
const written = (page: Page) => page.getByLabel('Definition')
const text = (definition: unknown) => JSON.stringify(definition, null, 2)

/** The call report under another title. */
const titled = (title: string) => ({ ...callPerformance(), title })

/** Everything that is kept of some reports: each as it is now, and its history. */
async function kept(request: APIRequestContext, ...ids: string[]) {
  const read = async (address: string) => (await request.get(address)).text()
  return (await Promise.all(ids.flatMap((id) => [read(`/api/reports/${id}`), read(`/api/reports/${id}/history`)]))).join('\n')
}

test('what is written of a report is saved only as that report, and stays written until it is saved or discarded', async ({
  app,
  page,
  request,
}) => {
  test.slow()
  await seed(request, app.database)
  const other = { ...callPerformance(), id: 'other-calls', title: 'Other calls' }
  await put(request, '/api/reports/call-performance', { definition: callPerformance() })
  await put(request, '/api/reports/other-calls', { definition: other })
  const before = await kept(request, 'call-performance', 'other-calls')

  await page.goto('/reports/view/call-performance?tab=definition')
  await expect(written(page)).toHaveValue(/"id": "call-performance"/)

  // Both reports are at revision 1. The definition of the other, pasted over this one, is not sent: it would be saved over the other.
  await written(page).fill(text({ ...other, title: 'Pasted over the first' }))
  await page.getByRole('button', { name: 'Save…' }).click()
  await expect(page.getByRole('alert')).toContainText('It was not sent to be saved:')
  await expect(page.getByRole('alert')).toContainText('$.id')
  await expect(page.getByRole('alert')).toContainText("says the ID 'other-calls', and the report that was opened is 'call-performance'")
  await expect(page.getByRole('dialog')).toHaveCount(0)
  expect(await kept(request, 'call-performance', 'other-calls')).toBe(before)

  // What is written and not saved is marked, in the list and over the report.
  await expect(reports(page).getByRole('link', { name: /Call performance/ })).toContainText('Unsaved')
  await expect(reports(page).getByRole('link', { name: /Other calls/ })).not.toContainText('Unsaved')
  await expect(page.locator('.detail-header')).toContainText('revision 1 · unsaved changes')

  // It stays as it is written, readable or not: on another tab of the report, on another report, in another part of the application.
  const unfinished = '{ "schemaVersion": 1, "id": "call-performance", '
  await written(page).fill(unfinished)
  await page.getByRole('link', { name: 'History' }).click()
  await expect(page.locator('details.revision')).toHaveCount(1)
  await page.getByRole('link', { name: 'Definition' }).click()
  await expect(written(page)).toHaveValue(unfinished)
  await reports(page).getByRole('link', { name: /Other calls/ }).click()
  await page.getByRole('link', { name: 'Definition' }).click()
  await expect(written(page)).toHaveValue(/"id": "other-calls"/)
  await features(page).getByRole('link', { name: 'Semantic Layer' }).click()
  await expect(page).toHaveURL(/\/semantic-layer/)
  await features(page).getByRole('link', { name: 'Reports' }).click()
  await reports(page).getByRole('link', { name: /Call performance/ }).click()
  await page.getByRole('link', { name: 'Definition' }).click()
  await expect(written(page)).toHaveValue(unfinished)

  // Closing the tab would lose it, so the browser asks first.
  const asked = page.waitForEvent('dialog')
  await page.close({ runBeforeUnload: true })
  const leaving = await asked
  expect(leaving.type()).toBe('beforeunload')
  await leaving.dismiss()
  await expect(written(page)).toHaveValue(unfinished)

  // Someone else saves the report. Here it is still shown as it was opened, and opening a row tells that it has moved on.
  await put(request, '/api/reports/call-performance', { definition: titled('As others see them'), basedOn: 1 })
  await page.getByRole('link', { name: 'Report', exact: true }).click()
  await page.getByRole('table', { name: 'Calls by geography', exact: true }).getByRole('button', { name: 'Open US' }).click()
  await page.getByRole('button', { name: 'Read revision 2' }).first().click()
  await expect(page.getByRole('heading', { name: 'As others see them' })).toBeVisible()
  await expect(page.locator('.detail-header')).toContainText('revision 2 · unsaved changes')

  // What was written is still there, and is still of revision 1: it says so.
  await page.getByRole('link', { name: 'Definition' }).click()
  await expect(written(page)).toHaveValue(unfinished)
  await expect(page.getByRole('status').filter({ hasText: 'This was written from revision 1' })).toContainText(
    'the report is at revision 2 now',
  )

  // Put right, it is still not saved over what the other saved.
  await written(page).fill(text(titled('As I see them')))
  await page.getByRole('button', { name: 'Save…' }).click()
  let dialog = page.getByRole('dialog', { name: 'Save report call-performance' })
  await dialog.getByRole('button', { name: 'Save report' }).click()
  await expect(dialog.getByRole('alert')).toContainText('was changed since revision 1, and is at revision 2 now')
  await dialog.getByRole('button', { name: 'Cancel' }).click()
  await expect(written(page)).toHaveValue(/"title": "As I see them"/)
  expect((await (await request.get('/api/reports/call-performance')).json()).definition.title).toBe('As others see them')

  // Discarded, the report is read as it is now, and nothing is marked as unsaved.
  await page.getByRole('button', { name: 'Discard what was written' }).click()
  await expect(written(page)).toHaveValue(/"title": "As others see them"/)
  await expect(page.getByRole('status').filter({ hasText: 'This was written from revision' })).toHaveCount(0)
  await expect(page.getByRole('button', { name: 'Discard what was written' })).toHaveCount(0)
  await expect(reports(page).getByText('Unsaved')).toHaveCount(0)
  await expect(page.locator('.detail-header')).not.toContainText('unsaved changes')

  // Written from the revision it is at, it is saved, and what was written is let go.
  await written(page).fill(text(titled('As I see them')))
  await expect(reports(page).getByRole('link', { name: /As others see them/ })).toContainText('Unsaved')
  await page.getByRole('button', { name: 'Save…' }).click()
  dialog = page.getByRole('dialog', { name: 'Save report call-performance' })
  await expect(dialog).toContainText('becomes revision 3 of the report')
  await dialog.getByRole('button', { name: 'Save report' }).click()
  await expect(page.getByRole('heading', { name: 'As I see them' })).toBeVisible()
  await expect(page.locator('.detail-header')).toContainText('revision 3')
  await expect(reports(page).getByText('Unsaved')).toHaveCount(0)

  // A new report is kept the same way, under a row of its own in the list. It is saved under the ID it gives, so it gives one.
  await reports(page).getByRole('button', { name: 'New', exact: true }).click()
  await written(page).fill(text({ ...callPerformance(), id: '' }))
  await page.getByRole('button', { name: 'Save…' }).click()
  await expect(page.getByRole('alert')).toContainText('A new report is kept under the ID its definition gives it.')
  await written(page).fill('{ "id": "half-written" ')
  await reports(page).getByRole('link', { name: /Other calls/ }).click()
  await expect(page.getByRole('heading', { name: 'Other calls' })).toBeVisible()
  await expect(reports(page).getByRole('link', { name: /New report/ })).toContainText('Unsaved')
  await page.getByRole('link', { name: 'Definition' }).click()
  await written(page).fill(text({ ...other, title: 'Half done' }))
  await reports(page).getByRole('link', { name: /New report/ }).click()
  await expect(written(page)).toHaveValue('{ "id": "half-written" ')
  await expect(reports(page).getByText('Unsaved')).toHaveCount(2)

  // Signing out lets go of everything that was written: nothing of it is there for whoever signs in next.
  await features(page).getByRole('button', { name: administrator.name, exact: true }).click()
  await page.getByRole('menu', { name: 'Your account' }).getByRole('menuitem', { name: 'Sign out' }).click()
  await page.getByLabel('Name').fill(administrator.name)
  await page.getByLabel('Password').fill(administrator.password)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await features(page).getByRole('link', { name: 'Reports' }).click()
  await expect(reports(page).getByRole('link', { name: /Other calls/ })).toBeVisible()
  await expect(reports(page).getByText('Unsaved')).toHaveCount(0)
  await reports(page).getByRole('button', { name: 'New', exact: true }).click()
  await expect(written(page)).toHaveValue(/"schemaVersion": 1/)

  // With nothing written, the browser does not ask before the page is read again.
  await page.reload()
  await expect(written(page)).toHaveValue(/"schemaVersion": 1/)
})

test('a report that was saved again is no longer read from the revision that was opened', async ({ app, page, request }) => {
  test.slow()
  await seed(request, app.database)
  await put(request, '/api/reports/call-performance', { definition: callPerformance() })

  await page.goto('/reports/view/call-performance')
  const countries = page.getByRole('table', { name: 'Calls by geography', exact: true })
  const rows = countries.locator(':scope > tbody > tr.report-row')
  await expect(rows).toHaveText([/CA\s*5\s*1\s*20%/, /US\s*5\s*3\s*60%/])
  await countries.getByRole('button', { name: 'Open US' }).click()
  const states = page.getByRole('table', { name: 'Calls by geography, level 2' })
  await expect(states.locator(':scope > tbody > tr.report-row')).toHaveCount(2)

  // In another session the report is saved again: the same query, node, and output, and another calculation under the same name.
  const again = callPerformance()
  again.queries[1].query.root.calculations[1].divide[1].scope = 'total'
  await put(request, '/api/reports/call-performance', { definition: again, basedOn: 1 })

  // A row opened here asks of revision 1, and is not read. The place says so, and so does the report, over everything it still shows.
  await states.getByRole('button', { name: 'Open NH' }).click()
  await expect(states.getByRole('alert')).toContainText('Not read: the report was saved again since it was opened here, and is at revision 2 now.')
  const changed = page.getByRole('alert').filter({ hasText: 'This report was saved again' })
  await expect(changed).toContainText('is at revision 2 now. What is shown here was read from revision 1, and nothing more is read from it.')
  await expect(rows).toHaveText([/CA\s*5\s*1\s*20%/, /US\s*5\s*3\s*60%/])
  await expect(page.locator('.detail-header')).toContainText('revision 1')

  // Nor are its first rows read from revision 1 any more, by whoever still asks for them so.
  const refused = await request.post('/api/reports/pages', {
    data: { report: 'call-performance', revision: 1, query: 'geography', node: 'countries' },
  })
  expect(refused.status()).toBe(409)
  expect(await refused.json()).toMatchObject({ code: 'ReportRevisionChanged', report: 'call-performance', requested: 1, latest: 2 })

  // Read again, it is revision 2 from the top, with what revision 2 works out.
  await changed.getByRole('button', { name: 'Read revision 2' }).click()
  await expect(page.locator('.detail-header')).toContainText('revision 2')
  await expect(rows).toHaveText([/CA\s*5\s*1\s*10%/, /US\s*5\s*3\s*30%/])
  await expect(page.getByRole('alert')).toHaveCount(0)
  await expect(states).toHaveCount(0)

  // Removed and saved again under the same ID, it goes on from its history, and is not the report that is open here either.
  expect((await request.delete('/api/reports/call-performance?basedOn=2')).status()).toBe(204)
  await put(request, '/api/reports/call-performance', { definition: callPerformance() })
  await countries.getByRole('button', { name: 'Open US' }).click()
  await expect(changed).toContainText('is at revision 4 now. What is shown here was read from revision 2')
  await changed.getByRole('button', { name: 'Read revision 4' }).click()
  await expect(page.locator('.detail-header')).toContainText('revision 4')
  await expect(rows).toHaveText([/CA\s*5\s*1\s*20%/, /US\s*5\s*3\s*60%/])

  // A definition that is not saved is looked at as before: it has no revision to be at.
  await page.getByRole('link', { name: 'Definition' }).click()
  await written(page).fill(text(again))
  await page.getByRole('button', { name: 'Preview' }).click()
  await expect(page.getByRole('table', { name: 'Calls by geography', exact: true }).locator(':scope > tbody > tr.report-row')).toHaveText([
    /CA\s*5\s*1\s*10%/,
    /US\s*5\s*3\s*30%/,
  ])
})
