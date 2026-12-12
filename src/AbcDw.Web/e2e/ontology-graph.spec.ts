import type { Locator, Page } from '@playwright/test'
import { expect, test } from './support/app.ts'
import { registerSales } from './support/ontology.ts'

// The graph of the ontology: all of it, the part around one object, and how it is laid out.

/** The drawing. */
const drawing = (page: Page) => page.locator('.ontology-graph')

/** The boxes of one kind: population, relation, or rule. */
const boxes = (page: Page, kind: string) => drawing(page).locator(`a.dependency-box.${kind}`)

/** The box of one object, by what it says to the one who points at it. */
const box = (page: Page, kind: string, id: string): Locator =>
  drawing(page).getByRole('link', { name: new RegExp(`^${kind} ${id}[:.]`) })

/** What the boxes of the relations say, in order of their words: where each stands is the layout's to decide. */
const relationsSaid = async (page: Page) => (await boxes(page, 'relation').locator('.dependency-label').allTextContents()).sort()

/** Where the middle of a box is in the window. */
async function middleOf(locator: Locator): Promise<{ x: number; y: number }> {
  const bounds = await locator.boundingBox()
  expect(bounds).not.toBeNull()
  return { x: bounds!.x + bounds!.width / 2, y: bounds!.y + bounds!.height / 2 }
}

test('the graph draws every population and relation, and the rules when asked', async ({ page, request }) => {
  await registerSales(request)
  await page.goto('/ontology')
  await page.getByRole('complementary', { name: 'Ontology' }).getByRole('link', { name: 'Graph' }).click()

  await expect(page).toHaveTitle('Graph · Ontology · AbcDw')
  await expect(boxes(page, 'population')).toHaveCount(7)
  await expect(boxes(page, 'relation')).toHaveCount(3)
  await expect(boxes(page, 'rule')).toHaveCount(0)

  // A line for each subset, and two for each relation: to its box, and on from it.
  await expect(drawing(page).locator('.dependency-line.subset')).toHaveCount(3)
  await expect(drawing(page).locator('.dependency-line.relation')).toHaveCount(6)
  expect(await relationsSaid(page)).toEqual(['contains', 'manages', 'places'])

  // A population stands below what it is a subset of.
  const party = await middleOf(box(page, 'population', 'party'))
  const customer = await middleOf(box(page, 'population', 'customer'))
  const keyAccount = await middleOf(box(page, 'population', 'key-account'))
  expect(party.y).toBeLessThan(customer.y)
  expect(customer.y).toBeLessThan(keyAccount.y)

  // The rules are left out of the whole until they are asked for: each with a line to what it is about and to what it refers to.
  await page.getByRole('checkbox', { name: 'Rules' }).check()
  await expect(boxes(page, 'rule')).toHaveCount(3)
  await expect(drawing(page).locator('.dependency-line.rule')).toHaveCount(3)
  await expect(drawing(page).locator('.dependency-line.reference')).toHaveCount(6)
})

test('a box leads to the part of the graph around it, and the box in the middle to its page', async ({ page, request }) => {
  await registerSales(request)
  await page.goto('/ontology/graph')

  await box(page, 'population', 'customer').click()

  // One step from a customer: what it is a subset of, its subset, the relation it places orders by with the
  // population at its other end, and the rules about it and that refer to it.
  await expect(page).toHaveURL(/\/ontology\/graph\?focus=customer$/)
  await expect(page.getByText('What is within one step of')).toBeVisible()
  await expect(boxes(page, 'population')).toHaveCount(4)
  await expect(box(page, 'population', 'party')).toBeVisible()
  await expect(box(page, 'population', 'key-account')).toBeVisible()
  await expect(box(page, 'population', 'sales-order')).toBeVisible()
  await expect(boxes(page, 'relation').locator('.dependency-label')).toHaveText(['places'])
  await expect(boxes(page, 'rule')).toHaveCount(2)
  await expect(drawing(page).locator('a.dependency-box.own')).toHaveCount(1)
  await expect(box(page, 'population', 'customer')).toContainClass('own')

  // Further out there is more: what a sales order contains, and the rule about sales orders.
  await page.getByRole('button', { name: '2 steps' }).click()
  await expect(page).toHaveURL(/focus=customer&steps=2$/)
  await expect(box(page, 'population', 'product')).toBeVisible()
  await expect(box(page, 'rule', 'large-order-is-approved')).toBeVisible()
  await expect(boxes(page, 'relation')).toHaveCount(2)
  expect(await relationsSaid(page)).toEqual(['contains', 'places'])

  // The rules can be left out here as well, except the one in the middle.
  await page.getByRole('checkbox', { name: 'Rules' }).uncheck()
  await expect(boxes(page, 'rule')).toHaveCount(0)
  await box(page, 'population', 'sales-order').click()
  await expect(page).toHaveURL(/focus=sales-order&steps=2$/)
  await expect(box(page, 'population', 'sales-order')).toContainClass('own')

  // The box in the middle leads to the page of its object.
  await box(page, 'population', 'sales-order').click()
  await expect(page).toHaveURL(/\/ontology\/objects\/sales-order$/)
  await expect(page.getByRole('heading', { level: 2, name: 'sales-order' })).toBeVisible()

  // And the page of an object leads to the part of the graph around it.
  await page.getByRole('link', { name: 'Show in the graph' }).click()
  await expect(page).toHaveURL(/\/ontology\/graph\?focus=sales-order$/)
  await expect(box(page, 'population', 'sales-order')).toContainClass('own')
})

test('any object can be put in the middle by its name, also a rule and a relation', async ({ page, request }) => {
  await registerSales(request)
  await page.goto('/ontology/graph')

  const pick = page.getByRole('combobox', { name: 'Put an object in the middle' })
  await pick.fill('approved')
  await expect(page.getByRole('listbox').getByRole('option')).toHaveText(['large-order-is-approvedLarge order is approved'])
  await pick.press('Enter')

  // A rule in the middle is drawn with what it is about and what it refers to.
  await expect(page).toHaveURL(/focus=large-order-is-approved$/)
  await expect(box(page, 'rule', 'large-order-is-approved')).toContainClass('own')
  await expect(box(page, 'population', 'sales-order')).toBeVisible()
  await expect(box(page, 'population', 'employee')).toBeVisible()
  await expect(box(page, 'rule', 'order-has-one-customer')).toBeVisible()
  await expect(drawing(page).locator('.dependency-line.rule')).toHaveCount(1)
  // Its own two references, and the one between two of the objects around it.
  await expect(drawing(page).locator('.dependency-line.reference')).toHaveCount(3)

  // A relation from a population to itself.
  await pick.fill('manages')
  await page.getByRole('listbox').getByRole('option', { name: 'employee--manages--employee' }).click()
  await expect(page).toHaveURL(/focus=employee--manages--employee$/)
  await expect(box(page, 'relation', 'employee--manages--employee')).toContainClass('own')
  await expect(boxes(page, 'population')).toHaveCount(1)
  await expect(drawing(page).locator('.dependency-line.relation')).toHaveCount(2)

  await page.getByRole('link', { name: 'Show everything' }).click()
  await expect(page).toHaveURL(/\/ontology\/graph$/)
  await expect(boxes(page, 'population')).toHaveCount(7)
})

test('the graph is laid out down or across, and the browser remembers which', async ({ page, request }) => {
  await registerSales(request)
  await page.goto('/ontology/graph?focus=customer')

  await expect(page.getByRole('button', { name: 'Vertical' })).toHaveAttribute('aria-pressed', 'true')
  const above = await middleOf(box(page, 'population', 'party'))
  const below = await middleOf(box(page, 'population', 'customer'))
  expect(above.y).toBeLessThan(below.y)

  await page.getByRole('button', { name: 'Horizontal' }).click()
  await expect(page.getByRole('button', { name: 'Horizontal' })).toHaveAttribute('aria-pressed', 'true')
  await expect(async () => {
    const before = await middleOf(box(page, 'population', 'party'))
    const after = await middleOf(box(page, 'population', 'customer'))
    expect(before.x).toBeLessThan(after.x)
  }).toPass()

  await page.reload()
  await expect(page.getByRole('button', { name: 'Horizontal' })).toHaveAttribute('aria-pressed', 'true')
})

test('a graph of nothing, and one around an object there is not, say so', async ({ page }) => {
  await page.goto('/ontology/graph')
  await expect(page.getByRole('heading', { level: 2, name: 'There is nothing to draw yet' })).toBeVisible()

  await page.goto('/ontology/graph?focus=supplier')
  await expect(page.getByRole('heading', { level: 2, name: 'There is no such object' })).toBeVisible()
  await page.locator('.empty-state').getByRole('link', { name: 'Show everything' }).click()
  await expect(page).toHaveURL(/\/ontology\/graph$/)
})
