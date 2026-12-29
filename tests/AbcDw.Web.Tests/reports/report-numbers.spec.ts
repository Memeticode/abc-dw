import type { APIRequestContext, Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'
import { put } from './calls.ts'

// How a report shows a number: from the digits the API sends, which are every digit the data
// has, in the way of the reader's language. A number longer than a browser's own numbers hold
// is not rounded on the way to the page.

/** Four figures: one longer than a browser's own numbers hold, the same below zero, one with no values, and an ordinary one. */
const figures = `
  CREATE TABLE reference.figure (id int NOT NULL PRIMARY KEY, amount decimal(28, 2), whole_amount bigint, share decimal(30, 10));
  GRANT SELECT ON reference.figure TO abcdw_consumer;
  INSERT INTO reference.figure VALUES
    (1, 9007199254740993.25, 9007199254740993, 0.3333333333),
    (2, -9007199254740993.25, -9007199254740993, -0.3333333333),
    (3, NULL, NULL, 0),
    (4, 1234.5, 1234, 12345678901234567.891234);
`

/** A table of the figures, one row for each: a decimal, a whole number, and a share shown as a percentage. */
const report = {
  schemaVersion: 1,
  id: 'figures',
  title: 'Figures',
  queries: [
    {
      id: 'all',
      query: {
        root: {
          id: 'figures',
          kind: 'members',
          source: { population: 'figures' },
          sorts: [{ output: 'figure', direction: 'ascending' }],
          fields: [
            { id: 'figure', path: 'id' },
            { id: 'amount', path: 'amount' },
            { id: 'whole', path: 'whole' },
            { id: 'share', path: 'share' },
          ],
        },
      },
    },
  ],
  root: {
    id: 'rows',
    kind: 'table',
    title: 'Figures',
    query: 'all',
    levels: [
      {
        node: 'figures',
        columns: [
          { output: 'figure', label: 'Figure' },
          { output: 'amount', label: 'Amount' },
          { output: 'whole', label: 'Whole' },
          { output: 'share', label: 'Share', format: 'percent' },
        ],
      },
    ],
  },
}

/** Puts the figures in the database, defines and maps them, saves the report of them, and opens it. */
async function open(page: Page, request: APIRequestContext, database: string) {
  sql(readEnvironment(), figures, database)
  await put(request, '/api/semantic/populations/figures', {
    definition: {
      singularId: 'figure',
      pluralId: 'figures',
      singularName: 'Figure',
      entityAttributeFields: [
        { id: 'id', kind: 'integer' },
        { id: 'amount', kind: 'number' },
        { id: 'whole', kind: 'integer' },
        { id: 'share', kind: 'number' },
      ],
      keyFields: ['id'],
    },
  })
  await put(request, '/api/semantic/populations/figures/mapping', {
    definition: {
      population: 'figures',
      core: {
        dataset: { schema: 'reference', name: 'figure' },
        fields: [
          ['id', 'id'],
          ['amount', 'amount'],
          ['whole', 'whole_amount'],
          ['share', 'share'],
        ].map(([field, column]) => ({ field, column: { name: column } })),
      },
    },
  })
  await put(request, '/api/reports/figures', { definition: report })
  await page.goto('/reports/view/figures')
}

/** What the cells of each row of the table say. */
async function expectRows(page: Page, expected: string[][]) {
  const rows = page.getByRole('table', { name: 'Figures', exact: true }).locator(':scope > tbody > tr')
  await expect(rows).toHaveCount(expected.length)
  for (const [at, cells] of expected.entries()) {
    await expect(rows.nth(at).locator('td')).toHaveText(cells)
  }
}

test('a number is shown with every digit it has, and a share as a percentage of them', async ({ app, page, request }) => {
  await open(page, request, app.database)

  // The digits are those of the data, which the API sends as text.
  const sent = await (
    await request.post('/api/reports/pages', { data: { report: 'figures', revision: 1, query: 'all', node: 'figures' } })
  ).json()
  expect(sent.rows[0].values).toMatchObject({ amount: '9007199254740993.25', whole: '9007199254740993', share: '0.3333333333' })

  await expectRows(page, [
    ['1', '9,007,199,254,740,993.25', '9,007,199,254,740,993', '33.33%'],
    ['2', '-9,007,199,254,740,993.25', '-9,007,199,254,740,993', '-33.33%'],
    ['3', '—', '—', '0%'],
    ['4', '1,234.5', '1,234', '1,234,567,890,123,456,789.12%'],
  ])
})

test.describe('in another language', () => {
  test.use({ locale: 'de-DE' })

  test('a number is shown with every digit it has, in the way of the language of the reader', async ({ app, page, request }) => {
    await open(page, request, app.database)
    await expectRows(page, [
      ['1', '9.007.199.254.740.993,25', '9.007.199.254.740.993', '33,33 %'],
      ['2', '-9.007.199.254.740.993,25', '-9.007.199.254.740.993', '-33,33 %'],
      ['3', '—', '—', '0 %'],
      ['4', '1.234,5', '1.234', '1.234.567.890.123.456.789,12 %'],
    ])
  })
})

test('in a browser that cannot format a number from its digits, one too long for it is shown as it is written and not rounded', async ({
  app,
  page,
  request,
}) => {
  // As a browser from before 2023 does: text is read as a number of the browser's own first, which rounds what is longer.
  await page.addInitScript(() => {
    const own = Object.getOwnPropertyDescriptor(Intl.NumberFormat.prototype, 'format')!
    Object.defineProperty(Intl.NumberFormat.prototype, 'format', {
      get(this: Intl.NumberFormat) {
        const format = own.get!.call(this) as (value: number | bigint) => string
        return (value: number | bigint | string) => format(typeof value === 'string' ? Number(value) : value)
      },
    })
  })
  await open(page, request, app.database)

  // What the browser holds exactly is shown in the way of the language. What it does not is shown plainly, with
  // every digit: a share with its point moved two places, which is the percentage.
  await expectRows(page, [
    ['1', '9007199254740993.25', '9007199254740993', '33.33%'],
    ['2', '-9007199254740993.25', '-9007199254740993', '-33.33%'],
    ['3', '—', '—', '0%'],
    ['4', '1,234.5', '1,234', '1234567890123456789.1234%'],
  ])
})
