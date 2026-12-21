import type { APIRequestContext, Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'

// The agent: the button at the foot of the navigation that is there only while the agent is
// available, its panel docked to the right of the page or under it, and a chat in the panel,
// answered as the answer comes. No test here has a provider asked: where an answer is needed,
// the test's host answers from a script, in the provider's place.

/** The key the tests keep for the provider. It lets nobody in anywhere. */
const key = 'sk-ant-only-for-the-browser-tests'

/** The settings of a host that answers for the agent from a script: each answer in turn, whatever is asked. */
const answering = (...answers: object[]) => ({ hostSettings: { AbcDw__Agent__Script: JSON.stringify(answers) } })

const navigation = (page: Page) => page.getByRole('navigation', { name: 'Features' })

/** The button at the foot of the navigation that opens and closes the panel. */
const agentButton = (page: Page) => navigation(page).getByRole('button', { name: 'Agent', exact: true })

/** The panel of the agent. */
const panel = (page: Page) => page.getByRole('complementary', { name: 'Agent', exact: true })

/** What was said in the chat that is open. */
const chat = (page: Page) => panel(page).getByRole('log')

/** The box to write to the agent in. */
const draft = (page: Page) => panel(page).getByLabel('Write to the agent')

/** Keeps a key and says whether the agent is offered with it, through the API. */
async function offer(request: APIRequestContext, isEnabled = true) {
  const kept = await request.put('/api/administration/secrets/claude_key', { data: { value: key } })
  expect(kept.status(), await kept.text()).toBe(200)
  const set = await request.put('/api/administration/agent', {
    data: { isEnabled, provider: 'Claude', model: 'claude-opus-5-5', secret: 'claude_key' },
  })
  expect(set.status(), await set.text()).toBe(200)
}

test('the agent is in the navigation only while it is available, and its panel docks to the right of the page or under it', async ({
  page,
  request,
}) => {
  // A deployment that offers no agent shows nothing of one.
  await offer(request, false)
  await page.goto('/administration/agents')
  await expect(page.getByRole('region', { name: 'Agents', exact: true })).toBeVisible()
  await expect(agentButton(page)).toHaveCount(0)
  await expect(panel(page)).toHaveCount(0)

  // Offered on the Administration page, it is there at once, for the page that offered it too.
  const form = page.locator('.agent-card')
  await form.getByLabel('Offer the agent to the users').check()
  await form.getByRole('button', { name: 'Save' }).click()
  await page.getByRole('dialog', { name: "Change the agent's settings" }).getByRole('button', { name: 'Save' }).click()
  await expect(agentButton(page)).toBeVisible()
  await expect(agentButton(page)).toHaveAttribute('aria-pressed', 'false')
  await expect(panel(page)).toHaveCount(0)

  // Opened, the panel stands to the right of the page, which gives up the room.
  const main = page.locator('main.app-main')
  const before = (await main.boundingBox())!
  await agentButton(page).click()
  await expect(panel(page)).toBeVisible()
  await expect(agentButton(page)).toHaveAttribute('aria-pressed', 'true')
  await expect(panel(page)).toContainText('The agent cannot look at this deployment yet')
  await expect(panel(page)).toContainText('What you write is sent to Anthropic')
  let beside = (await panel(page).boundingBox())!
  let page_ = (await main.boundingBox())!
  expect(beside.width).toBe(400)
  expect(beside.x).toBeGreaterThanOrEqual(page_.x + page_.width)
  expect(page_.width).toBeLessThan(before.width - 399)
  expect(beside.height).toBe(before.height)

  // The page is still worked in beside it.
  await page.getByRole('complementary', { name: 'Sections of Administration' }).getByRole('link', { name: 'Secrets' }).click()
  await expect(page.getByRole('region', { name: 'Secrets', exact: true })).toBeVisible()
  await expect(panel(page)).toBeVisible()

  // The edge is moved with the keyboard, and clicked twice it gives the panel its usual width back.
  const edge = page.getByRole('separator', { name: "Width of the agent's panel" })
  await edge.focus()
  await page.keyboard.press('ArrowLeft')
  await page.keyboard.press('ArrowLeft')
  await expect.poll(async () => (await panel(page).boundingBox())!.width).toBe(432)
  await edge.dblclick()
  await expect.poll(async () => (await panel(page).boundingBox())!.width).toBe(400)

  // Docked at the bottom, it is under the page, as wide as the page is.
  await panel(page).getByRole('button', { name: 'Dock at the bottom' }).click()
  await expect(panel(page).getByRole('button', { name: 'Dock to the right' })).toBeVisible()
  beside = (await panel(page).boundingBox())!
  page_ = (await main.boundingBox())!
  expect(beside.height).toBe(340)
  expect(beside.y).toBeGreaterThanOrEqual(page_.y + page_.height)
  expect(beside.width).toBe(before.width)
  expect(page_.width).toBe(before.width)

  // It is as it was left when the page is loaded again: open, and at the bottom.
  await page.reload()
  await expect(panel(page)).toBeVisible()
  await expect(panel(page).getByRole('button', { name: 'Dock to the right' })).toBeVisible()
  await page.getByRole('separator', { name: "Height of the agent's panel" }).focus()
  await page.keyboard.press('ArrowUp')
  await expect.poll(async () => (await panel(page).boundingBox())!.height).toBe(356)

  // A window too narrow for a panel beside the page has it at the bottom whatever was chosen.
  await panel(page).getByRole('button', { name: 'Dock to the right' }).click()
  await expect.poll(async () => (await panel(page).boundingBox())!.width).toBe(400)
  await page.setViewportSize({ width: 800, height: 720 })
  await expect(page.getByRole('separator', { name: "Height of the agent's panel" })).toBeVisible()
  await expect(panel(page).getByRole('button', { name: /^Dock/ })).toHaveCount(0)
  await page.setViewportSize({ width: 1280, height: 720 })
  await expect(page.getByRole('separator', { name: "Width of the agent's panel" })).toBeVisible()

  // No longer offered, the agent is gone from the page, panel and all, and back as it was when it is offered again.
  await offer(request, false)
  await page.reload()
  await expect(page.getByRole('region', { name: 'Secrets', exact: true })).toBeVisible()
  await expect(agentButton(page)).toHaveCount(0)
  await expect(panel(page)).toHaveCount(0)
  await offer(request)
  await page.reload()
  await expect(panel(page)).toBeVisible()

  // Closed, it stays closed.
  await panel(page).getByRole('button', { name: 'Close the agent' }).click()
  await expect(panel(page)).toHaveCount(0)
  await expect(agentButton(page)).toHaveAttribute('aria-pressed', 'false')
  await page.reload()
  await expect(agentButton(page)).toBeVisible()
  await expect(panel(page)).toHaveCount(0)
})

test.describe('a chat', () => {
  test.use(
    answering(
      { says: 'Orders are kept', waitsMs: 1500, then: ' in **two** datasets:\n\n- `orders`\n- `order_lines`' },
      { says: 'About a thousand a day.' },
      { says: 'It holds customers.' },
    ),
  )

  test('what is written is answered as the answer comes, kept, and there when the page is loaded again', async ({ page, request }) => {
    // Three answers, two pages loaded, and the list of chats: more than most tests do.
    test.slow()
    await offer(request)
    await page.goto('/reference-data')
    await agentButton(page).click()
    await expect(panel(page)).toContainText('New chat')

    // Enter sends. What was written stands in the chat at once, and the answer is told while it is written.
    await draft(page).fill('Which datasets hold orders?\nAnd since when?')
    await draft(page).press('Enter')
    await expect(chat(page).getByRole('listitem').first()).toContainText('Which datasets hold orders?\nAnd since when?')
    await expect(draft(page)).toHaveValue('')
    await expect(chat(page).getByRole('status')).toHaveText('The agent is writing…')
    await expect(chat(page)).toContainText('Orders are kept')
    await expect(chat(page)).not.toContainText('datasets:')
    await expect(panel(page).getByRole('button', { name: 'Stop' })).toBeVisible()
    await expect(panel(page).getByRole('button', { name: 'Send' })).toHaveCount(0)

    // Whole, it is shown as what it is: Markdown, with its emphasis and its list.
    const answer = chat(page).getByRole('listitem').filter({ hasText: 'Orders are kept' })
    await expect(answer.locator('strong')).toHaveText('two')
    await expect(answer.locator('li code')).toHaveText(['orders', 'order_lines'])
    await expect(chat(page).getByRole('status')).toHaveCount(0)
    await expect(panel(page).getByRole('button', { name: 'Send' })).toBeDisabled()

    // The chat is called by how its first message begins.
    await expect(panel(page).locator('.agent-title')).toContainText('Which datasets hold orders?')

    // Loaded again, the page has the panel and the chat as they were: the chat is kept by the deployment.
    await page.reload()
    await expect(chat(page)).toContainText('And since when?')
    await expect(chat(page).locator('strong')).toHaveText('two')

    // Shift and Enter begin a new line, and the button sends too.
    await draft(page).fill('How many are added')
    await draft(page).press('Shift+Enter')
    await draft(page).pressSequentially('a day?')
    await expect(draft(page)).toHaveValue('How many are added\na day?')
    await panel(page).getByRole('button', { name: 'Send' }).click()
    await expect(chat(page)).toContainText('About a thousand a day.')
    await expect(chat(page).locator('> li')).toHaveCount(4)

    // A new chat begins empty, and both are in the list, the one last written in first.
    await panel(page).getByRole('button', { name: 'New chat' }).click()
    await expect(chat(page).locator('> li')).toHaveCount(0)
    await draft(page).fill('What does the reference crm hold?')
    await draft(page).press('Enter')
    await expect(chat(page)).toContainText('It holds customers.')
    await panel(page).getByRole('button', { name: 'Your chats' }).click()
    const chats = panel(page).getByRole('list', { name: 'Your chats' })
    await expect(chats.locator('.agent-chat-title')).toHaveText(['What does the reference crm hold?', 'Which datasets hold orders?'])

    // A chat is given another title, opened from the list, and deleted there.
    await chats.getByRole('button', { name: 'Rename the chat Which datasets hold orders?' }).click()
    await chats.getByLabel('Title of the chat Which datasets hold orders?').fill('Where orders are')
    await chats.getByRole('button', { name: 'Save' }).click()
    await expect(chats.locator('.agent-chat-title')).toHaveText(['Where orders are', 'What does the reference crm hold?'])
    await chats.getByRole('button', { name: 'Where orders are' }).first().click()
    await expect(panel(page).locator('.agent-title')).toContainText('Where orders are')
    await expect(chat(page)).toContainText('About a thousand a day.')

    await panel(page).getByRole('button', { name: 'Your chats' }).click()
    await chats.getByRole('button', { name: 'Delete the chat Where orders are' }).click()
    const deleting = chats.getByRole('alertdialog', { name: 'Delete the chat Where orders are' })
    await expect(deleting).toContainText('What was said in it is gone.')
    await deleting.getByRole('button', { name: 'Delete' }).click()
    await expect(chats.locator('.agent-chat-title')).toHaveText(['What does the reference crm hold?'])
    await panel(page).getByRole('button', { name: 'Your chats' }).click()
    await expect(panel(page)).toContainText('New chat')
    expect(await (await request.get('/api/agent/chats')).json()).toHaveLength(1)
  })
})

test.describe('an answer that does not come to its end', () => {
  test.use(
    answering(
      { says: 'Counting the', waitsMs: 600_000, then: ' rows.' },
      { fails: "Claude did not let the deployment in: Anthropic refused the key that the agent's secret holds." },
      { declines: "It is against the provider's policy." },
      { says: 'There are 48,213.' },
    ),
  )

  test('is stopped, says why it failed or was declined, and is asked for again', async ({ page, request }) => {
    test.slow()
    await offer(request)
    await page.goto('/reference-data')
    await agentButton(page).click()
    await draft(page).fill('How many orders are there?')
    await draft(page).press('Enter')
    await expect(chat(page)).toContainText('Counting the')

    // Stopped, the answer stands as far as it got, and can be asked for again without writing anything more.
    await panel(page).getByRole('button', { name: 'Stop' }).click()
    await expect(chat(page)).toContainText('The answer was stopped here.')
    await expect(chat(page).getByRole('status')).toHaveCount(0)
    const again = panel(page).getByRole('button', { name: 'Ask again' })
    await again.click()

    // A failure says why in the chat, in the provider's words.
    await expect(chat(page)).toContainText("Anthropic refused the key that the agent's secret holds.")
    await again.click()
    await expect(chat(page)).toContainText("The provider declined to answer. It is against the provider's policy.")
    await again.click()

    // Answered, there is nothing more to ask again. All of it stays in the chat, as it happened.
    await expect(chat(page)).toContainText('There are 48,213.')
    await expect(again).toHaveCount(0)
    await expect(chat(page).locator('> li')).toHaveCount(5)
    await page.reload()
    await expect(chat(page)).toContainText('The answer was stopped here.')
    await expect(chat(page)).toContainText("Anthropic refused the key that the agent's secret holds.")
    await expect(chat(page)).toContainText('There are 48,213.')
  })
})

test.describe('an answer that is being written', () => {
  test.use(answering({ says: 'Counting the', waitsMs: 5000, then: ' rows: 48,213.' }))

  test('is followed from where it is by a page that is loaded again, and is written to its end with nobody there', async ({
    page,
    request,
  }) => {
    await offer(request)
    await page.goto('/reference-data')
    await agentButton(page).click()
    await draft(page).fill('How many orders are there?')
    await draft(page).press('Enter')
    await expect(chat(page)).toContainText('Counting the')

    // Loaded again in the middle of the answer, the page has what there is of it so far, and then the rest.
    await page.reload()
    await expect(chat(page)).toContainText('How many orders are there?')
    await expect(chat(page)).toContainText('Counting the')
    await expect(chat(page).getByRole('status')).toHaveText('The agent is writing…')
    await expect(panel(page).getByRole('button', { name: 'Stop' })).toBeVisible()
    await expect(chat(page)).toContainText('Counting the rows: 48,213.', { timeout: 15_000 })
    await expect(chat(page).getByRole('status')).toHaveCount(0)

    // The host wrote it and kept it: the chat holds it whoever asks.
    const chats = (await (await request.get('/api/agent/chats')).json()) as { id: string }[]
    const kept = await (await request.get(`/api/agent/chats/${chats[0].id}`)).json()
    expect(kept.messages).toMatchObject([
      { role: 'User', text: 'How many orders are there?' },
      { role: 'Agent', text: 'Counting the rows: 48,213.', end: 'Finished' },
    ])
  })
})
