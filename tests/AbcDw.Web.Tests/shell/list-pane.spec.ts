import type { Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'

// The list on the left of a feature: the edge beside it, which gives it its width, and
// collapsing it to give all the width to what is open. Every feature has the same, so the list
// of references stands for them all.

const list = (page: Page) => page.getByRole('complementary', { name: 'References' })
const edge = (page: Page) => page.getByRole('separator', { name: 'Width of the list' })

/** How wide the list is, in pixels. */
async function widthOf(page: Page) {
  return (await list(page).boundingBox())!.width
}

/** Where the list ends, in pixels from the left of the feature's own part of the page. */
async function rightEdgeOf(page: Page) {
  const box = (await list(page).boundingBox())!
  return box.x + box.width - (await page.locator('.split').boundingBox())!.x
}

/** Makes the list slide shut and open slowly enough to be held partway. */
async function slowDown(page: Page) {
  await page.addStyleTag({ content: '.split { --list-slide: 60s; }' })
}

/** Holds the list halfway through the time it takes to slide, which it is to be doing. */
async function holdSlideHalfway(page: Page) {
  const slides = await page.evaluate(() => {
    const slides = document
      .getAnimations()
      .filter((animation) => animation instanceof CSSTransition && animation.transitionProperty === '--list-shown')
    for (const slide of slides) {
      slide.pause()
      slide.currentTime = Number(slide.effect!.getTiming().duration) / 2
    }
    return slides.length
  })
  expect(slides).toBe(1)
}

/** Brings what the list is doing to its end. */
async function finishSliding(page: Page) {
  await page.evaluate(() => {
    for (const animation of document.getAnimations()) {
      if (animation instanceof CSSTransition) animation.finish()
    }
  })
}

/**
 * Takes hold of the edge with the pointer, to move it to where the list would be a width: in a
 * few steps, as a hand does, or in one.
 */
async function grabEdge(page: Page) {
  const handle = (await edge(page).boundingBox())!
  const left = (await page.locator('.split').boundingBox())!.x
  const y = handle.y + handle.height / 2
  await page.mouse.move(handle.x + handle.width / 2, y)
  await page.mouse.down()
  return {
    to: (width: number, steps = 4) => page.mouse.move(left + width, y, { steps }),
    letGo: () => page.mouse.up(),
  }
}

test('the box on the edge collapses the list and opens it again, and the list keeps what was typed in it', async ({ page }) => {
  await page.goto('/reference-data')
  const search = list(page).getByRole('searchbox', { name: 'Find a reference' })
  await search.fill('currency')

  await page.getByRole('button', { name: 'Collapse the list' }).click()
  await expect(list(page)).toBeHidden()
  await expect(page.getByRole('button', { name: 'Expand the list' })).toHaveAttribute('aria-expanded', 'false')
  await expect(edge(page)).toHaveAttribute('aria-valuetext', 'Collapsed')

  await page.getByRole('button', { name: 'Expand the list' }).click()
  await expect(list(page)).toBeVisible()
  await expect(search).toHaveValue('currency')
  await expect(page.getByRole('button', { name: 'Collapse the list' })).toHaveAttribute('aria-expanded', 'true')
})

test('the list slides out of sight as it collapses, and back in as it opens, at the width it has open', async ({ page }) => {
  await page.goto('/reference-data')
  await slowDown(page)
  const usual = await widthOf(page)

  // Partway out of sight, and as wide as it was, so that what is in it does not move about.
  await page.getByRole('button', { name: 'Collapse the list' }).click()
  await holdSlideHalfway(page)
  await expect(list(page)).toBeVisible()
  expect(await widthOf(page)).toBe(usual)
  expect(await rightEdgeOf(page)).toBeGreaterThan(30)
  expect(await rightEdgeOf(page)).toBeLessThan(usual - 30)
  await finishSliding(page)
  await expect(list(page)).toBeHidden()

  await page.getByRole('button', { name: 'Expand the list' }).click()
  await holdSlideHalfway(page)
  await expect(list(page)).toBeVisible()
  expect(await widthOf(page)).toBe(usual)
  expect(await rightEdgeOf(page)).toBeGreaterThan(30)
  expect(await rightEdgeOf(page)).toBeLessThan(usual - 30)
  await finishSliding(page)
  await expect.poll(() => rightEdgeOf(page)).toBe(usual)
})

test('while its edge is dragged the list follows the pointer, and pushed shut it slides out of sight', async ({ page }) => {
  await page.goto('/reference-data')
  await slowDown(page)
  const usual = await widthOf(page)

  // At once, where sliding there would take a minute.
  const edgeHeld = await grabEdge(page)
  await edgeHeld.to(usual + 60)
  await expect.poll(() => widthOf(page), { timeout: 2000 }).toBe(usual + 60)

  // Pushed shut in one move, it slides out of sight at the width it had, also once it is let go.
  await edgeHeld.to(100, 1)
  await holdSlideHalfway(page)
  await expect(list(page)).toBeVisible()
  await edgeHeld.letGo()
  expect(await widthOf(page)).toBe(usual + 60)
  expect(await rightEdgeOf(page)).toBeLessThan(usual)
  await finishSliding(page)
  await expect(list(page)).toBeHidden()
})

test('collapsed with the box, the list opens again at the width it was given', async ({ page }) => {
  await page.goto('/reference-data')
  const usual = await widthOf(page)
  const edgeHeld = await grabEdge(page)
  await edgeHeld.to(usual + 100)
  await edgeHeld.letGo()
  await expect.poll(() => widthOf(page)).toBe(usual + 100)

  await page.getByRole('button', { name: 'Collapse the list' }).click()
  await page.getByRole('button', { name: 'Expand the list' }).click()

  await expect.poll(() => widthOf(page)).toBe(usual + 100)
})

test('dragged narrower than it may be, the list collapses, and a click on what is left opens it at its usual width', async ({ page }) => {
  await page.goto('/reference-data')
  const usual = await widthOf(page)

  // Dragged back out before it is let go, it opens again where it is let go.
  let edgeHeld = await grabEdge(page)
  await edgeHeld.to(100)
  await expect(list(page)).toBeHidden()
  await edgeHeld.to(usual + 100)
  await expect(list(page)).toBeVisible()
  await edgeHeld.letGo()
  await expect.poll(() => widthOf(page)).toBe(usual + 100)

  // Let go there, it stays collapsed, and gives up the width it was given.
  edgeHeld = await grabEdge(page)
  await edgeHeld.to(100)
  await edgeHeld.letGo()
  await expect(list(page)).toBeHidden()
  await expect(edge(page)).toHaveAttribute('aria-valuetext', 'Collapsed')

  await edge(page).click()
  await expect(list(page)).toBeVisible()
  await expect.poll(() => widthOf(page)).toBe(usual)
})

test('moved with the keys narrower than it may be, the list collapses, and Enter collapses it and opens it again', async ({ page }) => {
  await page.goto('/reference-data')
  await edge(page).focus()

  await page.keyboard.press('Home')
  await expect.poll(() => widthOf(page)).toBe(160)
  await page.keyboard.press('ArrowLeft')
  await expect(list(page)).toBeHidden()

  // The first step back opens it as narrow as it may be.
  await page.keyboard.press('ArrowRight')
  await expect.poll(() => widthOf(page)).toBe(160)
  await page.keyboard.press('ArrowRight')
  await expect.poll(() => widthOf(page)).toBe(176)

  await page.keyboard.press('Enter')
  await expect(list(page)).toBeHidden()
  await page.keyboard.press('Enter')
  await expect.poll(() => widthOf(page)).toBe(176)
})

test('a list that was collapsed is collapsed on the next visit, and in the other features', async ({ page }) => {
  await page.goto('/reference-data')
  await page.getByRole('button', { name: 'Collapse the list' }).click()

  await page.reload()
  await expect(page.getByRole('heading', { level: 1, name: 'Reference Data' })).toBeVisible()
  await expect(list(page)).toBeHidden()

  await page.getByRole('navigation', { name: 'Features' }).getByRole('link', { name: 'Data Transformation' }).click()
  const transformations = page.getByRole('complementary', { name: 'Data transformation' })
  await expect(page.getByRole('heading', { level: 1, name: 'Data Transformation' })).toBeVisible()
  await expect(transformations).toBeHidden()

  await page.getByRole('button', { name: 'Expand the list' }).click()
  await expect(transformations).toBeVisible()
})
