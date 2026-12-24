import type { APIRequestContext, Locator, Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'

// What scrolls while the panel of the agent is open. Under a page the panel leaves the page
// little height, and then the panes of the page scroll what is in them, as they do in a high
// window: the page around them does not scroll as well. And a long chat scrolls in the panel:
// the window does not scroll with it. Both went wrong over what is positioned out of the flow
// of a pane, such as a heading that only a screen reader is told, which stood where it would
// have without the scrolling, below everything that was to be seen.

/** The key the tests keep for the provider. It lets nobody in anywhere. */
const key = 'sk-ant-only-for-the-browser-tests'

/** The settings of a host that answers for the agent from a script: each answer in turn, whatever is asked. */
const answering = (...answers: object[]) => ({ hostSettings: { AbcDw__Agent__Script: JSON.stringify(answers) } })

/** An answer of thirty paragraphs, which is more than the panel shows at once. */
const longAnswer = (number: number) =>
  Array.from({ length: 30 }, (_, line) => `Answer ${number}, paragraph ${line + 1}.`).join('\n\n')

/** The button at the foot of the navigation that opens and closes the panel. */
const agentButton = (page: Page) =>
  page.getByRole('navigation', { name: 'Features' }).getByRole('button', { name: 'Agent', exact: true })

/** The panel of the agent. */
const panel = (page: Page) => page.getByRole('complementary', { name: 'Agent', exact: true })

/** What was said in the chat that is open. */
const chat = (page: Page) => panel(page).getByRole('log')

/** How far something can be scrolled down, in pixels: nothing when all of it is to be seen. */
const scrollsDown = (part: Locator) => part.evaluate((element) => element.scrollHeight - element.clientHeight)

/** How far something can be scrolled sideways, in pixels. */
const scrollsSideways = (part: Locator) => part.evaluate((element) => element.scrollWidth - element.clientWidth)

/** Keeps a key and offers the agent with it, through the API. */
async function offer(request: APIRequestContext) {
  const kept = await request.put('/api/administration/secrets/claude_key', { data: { value: key } })
  expect(kept.status(), await kept.text()).toBe(200)
  const set = await request.put('/api/administration/agent', {
    data: {
      isEnabled: true,
      providers: [{ kind: 'Claude', secret: 'claude_key', models: ['claude-opus-5-5'] }],
      default: { provider: 'Claude', model: 'claude-opus-5-5' },
    },
  })
  expect(set.status(), await set.text()).toBe(200)
}

test('under a page, the panel leaves the scrolling to the panes of the page', async ({ page, request }) => {
  await offer(request)
  const created = await request.post('/api/references', {
    data: {
      id: 'currency',
      columns: [
        { name: 'code', dataKind: 'String', isNullable: false, maxLength: 10 },
        { name: 'name', dataKind: 'String' },
      ],
      keyColumns: ['code'],
    },
  })
  expect(created.status(), await created.text()).toBe(201)

  // The panel under the page, as high as it goes, which leaves the page a third of the window.
  await page.goto('/reference-data/currency')
  await agentButton(page).click()
  await panel(page).getByRole('button', { name: 'Dock at the bottom' }).click()
  await page.getByRole('separator', { name: "Height of the agent's panel" }).focus()
  await page.keyboard.press('End')
  await expect.poll(async () => (await panel(page).boundingBox())!.height).toBeGreaterThan(450)

  // A reference: its tab holds more than there is room for, and a heading for screen readers
  // alone that is positioned out of the flow. The tab scrolls, and the page around it does not.
  const feature = page.locator('.feature')
  const tab = page.locator('.tab-content.scroll')
  await expect(tab).toBeVisible()
  await expect(tab.locator('th .visually-hidden').first()).toBeAttached()
  await expect.poll(() => scrollsDown(tab)).toBeGreaterThan(0)
  expect(await scrollsDown(feature)).toBe(0)
  expect(await scrollsDown(page.locator('html'))).toBe(0)

  // Administration: its sections do not fit beside so low a page. The list of them scrolls, in
  // its own pane and not sideways, so the last is still reached, and the page does not scroll.
  await page.goto('/administration/agents')
  const sections = page.getByRole('complementary', { name: 'Sections of Administration' })
  const last = sections.getByRole('link', { name: 'Connections' })
  await expect(last).toBeAttached()
  await expect(panel(page)).toBeVisible()
  expect(await scrollsDown(feature)).toBe(0)
  await expect.poll(() => scrollsDown(sections)).toBeGreaterThan(0)
  expect(await scrollsSideways(sections)).toBe(0)
  await last.scrollIntoViewIfNeeded()
  const reached = (await last.boundingBox())!
  expect(reached.y + reached.height).toBeLessThanOrEqual((await panel(page).boundingBox())!.y)
  expect(await feature.evaluate((element) => element.scrollTop)).toBe(0)
})

test.describe('a long chat', () => {
  test.use(answering({ says: longAnswer(1) }, { says: longAnswer(2) }, { says: longAnswer(3) }))

  test('scrolls in the panel, and the window does not scroll with it', async ({ page, request }) => {
    await offer(request)
    await page.goto('/reference-data')
    await agentButton(page).click()

    // Three answers, each longer than the panel is high. Every message has words before it for
    // screen readers alone, positioned out of the flow, and the last of them are far down the chat.
    const draft = panel(page).getByLabel('Write to the agent')
    for (const number of [1, 2, 3]) {
      await draft.fill(`Tell me a lot, time ${number}.`)
      await draft.press('Enter')
      await expect(chat(page)).toContainText(`Answer ${number}, paragraph 30.`)
      await expect(chat(page).getByRole('status')).toHaveCount(0)
    }

    await expect(chat(page).getByText('The agent answered:')).toHaveCount(3)

    // Beside the page: the chat scrolls, and the window has nothing to scroll to.
    const body = panel(page).locator('.agent-body')
    const window_ = page.locator('html')
    expect(await scrollsDown(body)).toBeGreaterThan(1000)
    expect(await scrollsDown(window_)).toBe(0)

    // Under the page, where the chat begins lower in the window: the same.
    await panel(page).getByRole('button', { name: 'Dock at the bottom' }).click()
    await expect(panel(page).getByRole('button', { name: 'Dock to the right' })).toBeVisible()
    expect(await scrollsDown(body)).toBeGreaterThan(1000)
    expect(await scrollsDown(window_)).toBe(0)
  })
})
