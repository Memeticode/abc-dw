import type { APIRequestContext, Locator, Page } from '@playwright/test'
import { expect, test } from './support/app.ts'

// The graph of the transformations. Its layout is the one the graph of the ontology uses as
// well, so that it still stands each thing past what it reads is checked here, in a browser.

/** Registers a transformation of one column, which reads what its SQL names. */
async function registerTransformation(request: APIRequestContext, id: string, sql: string) {
  const answer = await request.post('/api/transformations', {
    data: { id, sql, columns: [{ name: 'id', dataKind: 'Int64', isNullable: false }], idColumns: ['id'] },
  })
  expect(answer.status(), await answer.text()).toBe(201)
}

/** Three transformations in a chain, and a fourth that reads the first as well: a diamond with a tail. */
async function registerChain(request: APIRequestContext) {
  await registerTransformation(request, 'landed', 'SELECT CAST(1 AS bigint) AS id')
  await registerTransformation(request, 'cleaned', 'SELECT id FROM warehouse.landed')
  await registerTransformation(request, 'counted', 'SELECT id FROM warehouse.landed')
  await registerTransformation(
    request,
    'reported',
    'SELECT cleaned.id FROM warehouse.cleaned AS cleaned JOIN warehouse.counted AS counted ON counted.id = cleaned.id',
  )
}

const drawing = (page: Page) => page.locator('.dependency-graph')

/** The box of one transformation, which says its ID. */
const box = (page: Page, id: string): Locator =>
  drawing(page)
    .locator('.dependency-box')
    .filter({ has: page.locator('.dependency-label', { hasText: new RegExp(`^${id}$`) }) })

async function middleOf(locator: Locator): Promise<{ x: number; y: number }> {
  const bounds = await locator.boundingBox()
  expect(bounds).not.toBeNull()
  return { x: bounds!.x + bounds!.width / 2, y: bounds!.y + bounds!.height / 2 }
}

test('every transformation stands past what it reads, across and down', async ({ page, request }) => {
  await registerChain(request)
  await page.goto('/data-transformation/graph')

  await expect(drawing(page).locator('.dependency-box')).toHaveCount(4)
  await expect(drawing(page).locator('.dependency-line')).toHaveCount(4)

  // Across: what is read stands to the left of what reads it, and the two in the middle one above the other.
  const landed = await middleOf(box(page, 'landed'))
  const cleaned = await middleOf(box(page, 'cleaned'))
  const counted = await middleOf(box(page, 'counted'))
  const reported = await middleOf(box(page, 'reported'))
  expect(landed.x).toBeLessThan(cleaned.x)
  expect(cleaned.x).toBeLessThan(reported.x)
  expect(cleaned.x).toBeCloseTo(counted.x, 0)
  expect(cleaned.y).toBeLessThan(counted.y)
  // The first and the last stand level with the middle of the two between them.
  expect(landed.y).toBeCloseTo((cleaned.y + counted.y) / 2, 0)
  expect(reported.y).toBeCloseTo(landed.y, 0)

  // Down: what is read stands above what reads it.
  await page.getByRole('button', { name: 'Vertical' }).click()
  await expect(async () => {
    const above = await middleOf(box(page, 'landed'))
    const between = await middleOf(box(page, 'cleaned'))
    const beside = await middleOf(box(page, 'counted'))
    const below = await middleOf(box(page, 'reported'))
    expect(above.y).toBeLessThan(between.y)
    expect(between.y).toBeLessThan(below.y)
    expect(between.y).toBeCloseTo(beside.y, 0)
    expect(between.x).toBeLessThan(beside.x)
  }).toPass()
})

test('the graph of one transformation shows the chains it is part of, and a box leads on', async ({ page, request }) => {
  await registerChain(request)
  await page.goto('/data-transformation/transformations/cleaned?tab=dependencies')

  // What it reads and what reads it, and not what stands beside it.
  await expect(drawing(page).locator('.dependency-box')).toHaveCount(3)
  await expect(drawing(page).locator('.dependency-box.own')).toHaveCount(1)
  await expect(box(page, 'cleaned')).toContainClass('own')
  await expect(box(page, 'counted')).toHaveCount(0)
  await expect(drawing(page).locator('.dependency-line.own')).toHaveCount(2)

  await box(page, 'reported').click()
  await expect(page).toHaveURL(/\/transformations\/reported\?tab=dependencies$/)
  await expect(box(page, 'reported')).toContainClass('own')
  await expect(drawing(page).locator('.dependency-box')).toHaveCount(4)
})
