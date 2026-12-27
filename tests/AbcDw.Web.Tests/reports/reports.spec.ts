import { readFileSync } from 'node:fs'
import path from 'node:path'
import type { APIRequestContext } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, repoRoot, sql } from '../support/environment.ts'

// The Reports feature: a report is written as its definition, checked against the semantic
// layer, looked at before it is saved, and kept with a history. Shown, its number and its
// table are read from the data, a row opens into the rows under it, and what can no longer be
// read says so in its place.

/** The call report the core's tests keep: a count of all calls, and the calls by country, by state, and one by one. */
const callPerformance = (): Record<string, any> =>
  JSON.parse(
    readFileSync(
      path.join(repoRoot, 'tests', 'AbcDw.Core.Tests', 'Reporting', 'Fixtures', 'call-performance.report.json'),
      'utf8',
    ),
  )

/** Ten calls to the people of three states of two countries, four of them hot. */
const calls = `
  CREATE TABLE reference.person (id int NOT NULL PRIMARY KEY, name varchar(40), country varchar(10), state varchar(10));
  CREATE TABLE reference.call (id bigint NOT NULL PRIMARY KEY, status varchar(20), duration decimal(9, 2), placed_on date, person_id int);
  GRANT SELECT ON reference.person, reference.call TO abcdw_consumer;
  INSERT INTO reference.person VALUES (1, 'Person of MA', 'US', 'MA'), (2, 'Person of NH', 'US', 'NH'), (3, 'Person of ON', 'CA', 'ON');
  INSERT INTO reference.call VALUES
    (1, 'hot', 10, DATE '2026-03-01', 1), (2, 'cold', 20, DATE '2026-03-02', 1), (3, 'cold', 30, DATE '2026-03-03', 1),
    (4, 'hot', 40, DATE '2026-03-04', 2), (5, 'hot', 50, DATE '2026-03-05', 2),
    (6, 'hot', 60, DATE '2026-03-06', 3), (7, 'cold', 70, DATE '2026-03-07', 3), (8, 'cold', 80, DATE '2026-03-08', 3),
    (9, 'cold', 90, DATE '2026-03-09', 3), (10, 'cold', 100, DATE '2026-03-10', 3);
`

async function put(request: APIRequestContext, address: string, data: unknown) {
  const answer = await request.put(address, { data })
  expect(answer.status(), await answer.text()).toBe(200)
  return answer.json()
}

/** The call, with what is said of all calls: how they are cut, and how many there are, under the ID given. */
const call = (count: string) => ({
  id: 'call',
  name: 'Call',
  attributeFields: [
    { id: 'id', kind: 'integer' },
    { id: 'status', kind: 'text' },
    { id: 'duration', kind: 'number' },
    { id: 'placed-on', kind: 'date' },
  ],
  relationFields: [{ id: 'person', target: 'person' }],
  keyFields: ['id'],
  universalPopulation: {
    name: 'All Calls',
    segmentFields: [
      { id: 'country', kind: 'text', expression: 'person.country' },
      { id: 'state', kind: 'text', expression: 'person.state' },
    ],
    attributeFields: [{ id: count, kind: 'integer', expression: 'count()' }],
  },
})

/** Puts the calls in the database, defines them in the semantic layer, and maps them to their tables. */
async function seed(request: APIRequestContext, database: string) {
  sql(readEnvironment(), calls, database)
  await put(request, '/api/semantic/entities/person', {
    definition: {
      id: 'person',
      name: 'Person',
      attributeFields: [
        { id: 'id', kind: 'integer' },
        { id: 'name', kind: 'text' },
        { id: 'country', kind: 'text' },
        { id: 'state', kind: 'text' },
      ],
      keyFields: ['id'],
    },
  })
  await put(request, '/api/semantic/entities/call', { definition: call('total-calls') })
  await put(request, '/api/semantic/populations/hot-leads', {
    definition: { id: 'hot-leads', name: 'Hot Leads', comprisedOf: 'call', condition: 'equals(status, "hot")' },
  })
  const mapped = (entity: string, fields: [string, string][]) => ({
    definition: {
      entity,
      core: {
        dataset: { schema: 'reference', name: entity },
        fields: fields.map(([field, column]) => ({ field, column: { name: column } })),
      },
    },
  })
  await put(
    request,
    '/api/semantic/entities/person/mapping',
    mapped('person', [
      ['id', 'id'],
      ['name', 'name'],
      ['country', 'country'],
      ['state', 'state'],
    ]),
  )
  await put(
    request,
    '/api/semantic/entities/call/mapping',
    mapped('call', [
      ['id', 'id'],
      ['status', 'status'],
      ['duration', 'duration'],
      ['placed-on', 'placed_on'],
      ['person', 'person_id'],
    ]),
  )
}

test('a report is written, checked, looked at, saved, and read from the data with rows that open', async ({
  app,
  page,
  request,
}) => {
  test.slow()
  await seed(request, app.database)

  await page.goto('/')
  await page.getByRole('link', { name: 'Reports' }).click()
  await expect(page).toHaveURL(/\/reports$/)
  await expect(page).toHaveTitle('Reports · AbcDw')
  const list = page.getByRole('complementary', { name: 'Reports' })
  await expect(list.getByText('There are no reports yet.')).toBeVisible()
  await expect(page.getByRole('heading', { name: 'No report selected' })).toBeVisible()

  // A new report starts as every part a report has, with nothing in it.
  await list.getByRole('button', { name: 'New', exact: true }).click()
  await expect(page).toHaveURL(/\/reports\/new$/)
  await expect(page).toHaveTitle('New report · Reports · AbcDw')
  const written = page.getByLabel('Definition')
  await expect(written).toHaveValue(/"schemaVersion": 1/)

  // What is written and is no JSON is said at once. What is no report is told by the server, each thing with where it is.
  await written.fill('{ "schemaVersion": 1, ')
  await page.getByRole('button', { name: 'Check' }).click()
  await expect(page.getByRole('alert')).toContainText('What is written is no JSON.')

  const wrong = callPerformance()
  wrong.root.children[1].levels[2].columns[2].output = 'hot-rate'
  await written.fill(JSON.stringify(wrong, null, 2))
  await page.getByRole('button', { name: 'Check' }).click()
  await expect(page.getByRole('alert')).toContainText('One thing is wrong with it:')
  await expect(page.getByRole('alert')).toContainText('$.root.children[1].levels[2].columns[2].output')
  await expect(page.getByRole('alert')).toContainText("shows output 'hot-rate' of node 'calls'")

  // Put right, it holds, and is looked at as it would be shown before anything is kept.
  await written.fill(JSON.stringify(callPerformance(), null, 2))
  await page.getByRole('button', { name: 'Check' }).click()
  await expect(page.getByRole('status').filter({ hasText: 'It holds' })).toBeVisible()
  await page.getByRole('button', { name: 'Preview' }).click()
  await expect(page.getByRole('figure', { name: 'Total calls' })).toContainText('10')
  await expect(page.getByRole('table', { name: 'Calls by geography', exact: true }).locator('tbody tr')).toHaveText([
    /CA\s*5\s*1\s*20%/,
    /US\s*5\s*3\s*60%/,
  ])
  expect(await (await request.get('/api/reports')).json()).toEqual([])

  // Saved, it is opened as the report it is.
  await page.getByRole('button', { name: 'Save…' }).click()
  let dialog = page.getByRole('dialog', { name: 'Save the new report' })
  await dialog.getByLabel('Why').fill('What sales looks at each morning.')
  await dialog.getByRole('button', { name: 'Save report' }).click()
  await expect(page).toHaveURL(/\/reports\/view\/call-performance$/)
  await expect(page).toHaveTitle('call-performance · Reports · AbcDw')
  await expect(page.getByRole('heading', { name: 'Call performance' })).toBeVisible()
  await expect(page.locator('.detail-header')).toContainText('report: call-performance · revision 1')
  await expect(list.getByRole('link', { name: 'Call performance' })).toBeVisible()
  await expect(page.getByRole('navigation', { name: 'Views of the report' }).getByRole('link')).toHaveText([
    'Report',
    'Definition',
    'History',
  ])

  // The number, and the countries. A share is as the query gives it, shown as a percentage.
  await expect(page.getByRole('figure', { name: 'Total calls' })).toContainText('10')
  const countries = page.getByRole('table', { name: 'Calls by geography', exact: true })
  await expect(countries.locator(':scope > thead th')).toHaveText(['', 'Country', 'Calls', 'Hot leads', 'Hot rate'])
  await expect(countries.locator(':scope > tbody > tr')).toHaveText([/CA\s*5\s*1\s*20%/, /US\s*5\s*3\s*60%/])

  // A country opens into its states, under headings of their own, and a state into its calls.
  await countries.getByRole('button', { name: 'Open US' }).click()
  const states = page.getByRole('table', { name: 'Calls by geography, level 2' })
  await expect(states.locator(':scope > thead th')).toHaveText(['', 'State', 'Calls', 'Hot leads', 'Hot rate', 'Share of country'])
  await expect(states.locator(':scope > tbody > tr')).toHaveText([/MA\s*3\s*1\s*33\.33%\s*60%/, /NH\s*2\s*2\s*100%\s*40%/])
  await states.getByRole('button', { name: 'Open MA' }).click()
  const callsOfState = page.getByRole('table', { name: 'Calls by geography, level 3' })
  await expect(callsOfState.locator(':scope > tbody > tr')).toHaveText([
    /1\s*Person of MA\s*hot/,
    /2\s*Person of MA\s*cold/,
    /3\s*Person of MA\s*cold/,
  ])
  await states.getByRole('button', { name: 'Close MA' }).click()
  await expect(callsOfState).toHaveCount(0)

  // The people of Massachusetts move away. Its row is still on the page, and opened it says that it is no longer there.
  sql(readEnvironment(), "UPDATE reference.person SET state = 'VT' WHERE state = 'MA'", app.database)
  await states.getByRole('button', { name: 'Open MA' }).click()
  await expect(page.getByRole('alert')).toContainText('opened under a row that is no longer there')
  await page.getByRole('button', { name: 'Read the report again' }).click()
  await expect(states.locator(':scope > tbody > tr')).toHaveText([/NH\s*2\s*2\s*100%\s*40%/, /VT\s*3\s*1\s*33\.33%\s*60%/])
  await expect(page.getByRole('alert')).toHaveCount(0)

  // Its definition is changed where it is written, and saved as the next revision.
  await page.getByRole('link', { name: 'Definition' }).click()
  await expect(page).toHaveURL(/\?tab=definition$/)
  await expect(page).toHaveTitle('call-performance · Definition · Reports · AbcDw')
  const retitled = callPerformance()
  retitled.title = 'How the calls went'
  await page.getByLabel('Definition').fill(JSON.stringify(retitled, null, 2))
  await page.getByRole('button', { name: 'Save…' }).click()
  dialog = page.getByRole('dialog', { name: 'Save report call-performance' })
  await expect(dialog).toContainText('becomes revision 2 of the report')
  await dialog.getByLabel('Why').fill('A title that says more.')
  await dialog.getByRole('button', { name: 'Save report' }).click()
  await expect(page.getByRole('heading', { name: 'How the calls went' })).toBeVisible()
  await expect(page.locator('.detail-header')).toContainText('revision 2')
  await expect(page).toHaveURL(/\/reports\/view\/call-performance$/)

  // Changed by someone else in the meantime, what is written here is not saved over it, and the report is read again.
  await page.getByRole('link', { name: 'Definition' }).click()
  const theirs = callPerformance()
  theirs.title = 'Calls, as others see them'
  await put(request, '/api/reports/call-performance', { definition: theirs, basedOn: 2 })
  const mine = callPerformance()
  mine.title = 'Calls, as I see them'
  await page.getByLabel('Definition').fill(JSON.stringify(mine, null, 2))
  await page.getByRole('button', { name: 'Save…' }).click()
  dialog = page.getByRole('dialog', { name: 'Save report call-performance' })
  await dialog.getByRole('button', { name: 'Save report' }).click()
  await expect(dialog.getByRole('alert')).toContainText('was changed since revision 2, and is at revision 3 now')
  await dialog.getByRole('button', { name: 'Read revision 3 in place of what is written here' }).click()
  await expect(dialog).toHaveCount(0)
  await expect(page.getByRole('heading', { name: 'Calls, as others see them' })).toBeVisible()
  await expect(page.getByLabel('Definition')).toHaveValue(/"title": "Calls, as others see them"/)

  // Its history says each time it was saved, by whom and why, and what changed.
  await page.getByRole('link', { name: 'History' }).click()
  await expect(page).toHaveTitle('call-performance · History · Reports · AbcDw')
  const entries = page.locator('details.revision')
  await expect(entries.locator('summary')).toHaveText([
    /Changed\s*Revision 3/,
    /Changed\s*Revision 2.*e2e_admin/,
    /Registered\s*Revision 1.*e2e_admin/,
  ])
  await entries.nth(1).locator('summary').click()
  await expect(entries.nth(1)).toContainText('A title that says more.')
  await expect(entries.nth(1).locator('pre ins').last()).toContainText('the calls went')
  await expect(entries.nth(1).locator('pre del').first()).toContainText('Call')

  // The semantic layer changes under it: the count of calls gets another ID. The report is still there, and says what it no longer finds.
  await put(request, '/api/semantic/entities/call', { definition: call('calls-made') })
  await page.reload()
  await page.getByRole('link', { name: 'Report', exact: true }).click()
  await expect(list.getByRole('link', { name: /Calls, as others see them/ })).toContainText('Does not hold')
  await expect(page.locator('.detail-header')).toContainText('does not hold')
  await expect(page.locator('.report-errors')).toContainText('no longer holds against it')
  await expect(page.locator('.report-errors')).toContainText('$.queries[0].query.root.attributes[0].attribute')
  await expect(page.getByRole('figure', { name: 'Total calls' }).getByRole('alert')).toBeVisible()

  // Removed, it is gone from the list, and its address says there is no such report.
  await page.getByRole('button', { name: 'Remove' }).click()
  dialog = page.getByRole('dialog', { name: 'Remove report call-performance' })
  await dialog.getByLabel('Why').fill('The model moved on.')
  await dialog.getByRole('button', { name: 'Remove report' }).click()
  await expect(page).toHaveURL(/\/reports$/)
  await expect(list.getByText('There are no reports yet.')).toBeVisible()
  await page.goto('/reports/view/call-performance')
  await expect(page.getByRole('heading', { name: 'There is no such report' })).toBeVisible()
})
