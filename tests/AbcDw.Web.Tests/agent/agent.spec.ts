import type { APIRequestContext, Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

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
    data: {
      isEnabled,
      providers: [{ kind: 'Claude', secret: 'claude_key', models: ['claude-opus-5-5'] }],
      default: { provider: 'Claude', model: 'claude-opus-5-5' },
    },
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
  await expect(panel(page)).toContainText('It can look at the reference data, data sources, transformations, and validations of this deployment')
  await expect(panel(page)).not.toContainText('is sent to')

  // The button that sends what is written stands beside the box to write in, at the middle of its height, and shows
  // an icon and no words: what it does is its name.
  const box = (await draft(page).boundingBox())!
  const send = panel(page).getByRole('button', { name: 'Send' })
  await expect(send).toHaveText('')
  await expect(send.locator('svg')).toBeVisible()
  const sending = (await send.boundingBox())!
  expect(sending.x).toBeGreaterThanOrEqual(box.x + box.width)
  expect(Math.abs(sending.y + sending.height / 2 - (box.y + box.height / 2))).toBeLessThanOrEqual(1)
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

test.describe('the name of a chat', () => {
  // The script names the first chat that asks for a name, and has none for the second.
  test.use(
    answering(
      { names: '"Datasets with orders."' },
      { says: 'Orders are kept', waitsMs: 3000, then: ' in two datasets.' },
      { says: 'About a thousand a day.' },
      { says: 'It holds customers.' },
    ),
  )

  test('says what its first message is about, comes while the answer is written, and gives way to a title its user types', async ({
    page,
    request,
  }) => {
    test.slow()
    await offer(request)
    await page.goto('/reference-data')
    await agentButton(page).click()
    const title = panel(page).locator('.agent-title')
    await expect(title).toContainText('New chat')

    // The chat is named by its first message, in a few words that are no question, while its answer is still being written.
    await draft(page).fill('Which datasets hold orders?\nAnd since when?')
    await draft(page).press('Enter')
    await expect(title).toContainText('Datasets with orders')
    await expect(title).not.toContainText('Which datasets hold orders?')
    await expect(panel(page).getByRole('button', { name: 'Stop' })).toBeVisible()
    await expect(chat(page)).toContainText('Orders are kept in two datasets.')
    await expect(title.locator('span')).toHaveText('Datasets with orders')

    // The list of chats calls it the same, and so does the deployment.
    await panel(page).getByRole('button', { name: 'Your chats' }).click()
    const chats = panel(page).getByRole('list', { name: 'Your chats' })
    await expect(chats.locator('.agent-chat-title')).toHaveText(['Datasets with orders'])
    await panel(page).getByRole('button', { name: 'Your chats' }).click()
    expect(((await (await request.get('/api/agent/chats')).json()) as { title: string }[]).map((each) => each.title)).toEqual([
      'Datasets with orders',
    ])

    // What is written next leaves the name, and it is there when the page is loaded again.
    await draft(page).fill('How many are added a day?')
    await draft(page).press('Enter')
    await expect(chat(page)).toContainText('About a thousand a day.')
    await expect(title).toContainText('Datasets with orders')
    await page.reload()
    await expect(chat(page)).toContainText('About a thousand a day.')
    await expect(title).toContainText('Datasets with orders')

    // A chat that no name is had for is called by how its first message begins, as before.
    await panel(page).getByRole('button', { name: 'New chat' }).click()
    await draft(page).fill('What does the reference crm hold?')
    await draft(page).press('Enter')
    await expect(chat(page)).toContainText('It holds customers.')
    await expect(title).toContainText('What does the reference crm hold?')

    // A title its user types stands in the place of the name.
    await panel(page).getByRole('button', { name: 'Your chats' }).click()
    await expect(chats.locator('.agent-chat-title')).toHaveText(['What does the reference crm hold?', 'Datasets with orders'])
    await chats.getByRole('button', { name: 'Rename the chat Datasets with orders' }).click()
    await chats.getByLabel('Title of the chat Datasets with orders').fill('Where orders are')
    await chats.getByRole('button', { name: 'Save' }).click()
    await expect(chats.locator('.agent-chat-title')).toHaveText(['Where orders are', 'What does the reference crm hold?'])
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

test.describe('the page that is open beside the chat', () => {
  test.use(answering({ says: 'It holds two countries.' }, { says: 'That is where the agent is set up.' }, { says: 'Then I do not know where you are.' }))

  test('is sent with what is written there, and the chat shows what was written and nothing of the page', async ({ page, request }) => {
    await offer(request)
    const created = await request.post('/api/references', {
      data: { id: 'countries', columns: [{ name: 'code', dataKind: 'String', isNullable: false }], keyColumns: ['code'] },
    })
    expect(created.status(), await created.text()).toBe(201)

    /** What the next message that is sent says of the page it is written on. It is sent once the chat is read and takes one. */
    const sent = async (text: string) => {
      await draft(page).fill(text)
      await expect(panel(page).getByRole('button', { name: 'Send' })).toBeEnabled()
      const [asked] = await Promise.all([
        page.waitForRequest((each) => each.method() === 'POST' && each.url().endsWith('/messages')),
        draft(page).press('Enter'),
      ])
      return asked.postDataJSON() as { text: string; page?: { address: string; title: string } }
    }

    // The agent is told which page is open, as the browser's tab calls it without the deployment's name, and at which address.
    await page.goto('/reference-data/countries?tab=rows')
    await agentButton(page).click()
    expect(await sent('What does this hold?')).toEqual({
      text: 'What does this hold?',
      page: { address: '/reference-data/countries?tab=rows', title: 'countries · Rows · Reference Data' },
    })
    await expect(chat(page)).toContainText('It holds two countries.')

    // The chat shows what was written as it was written: where it was written is the agent's to know, and not shown.
    const written = chat(page).locator('> li.from-user')
    await expect(written).toHaveText(['You wrote: What does this hold?'])

    // Another page is worked in beside the chat, and what is written next is sent with that one.
    await page.getByRole('navigation', { name: 'Features' }).getByRole('link', { name: 'Administration' }).click()
    await page.getByRole('complementary', { name: 'Sections of Administration' }).getByRole('link', { name: 'Agents' }).click()
    await expect(page).toHaveTitle('Agents · Administration · AbcDw')
    expect((await sent('And what is this?')).page).toEqual({ address: '/administration/agents', title: 'Agents · Administration' })
    await expect(chat(page)).toContainText('That is where the agent is set up.')

    // An address that is no page of the application is not told: the message is sent without one.
    await page.goto('/reference-data/countries/nowhere')
    await expect(page).toHaveTitle('There is no such page · AbcDw')
    expect(await sent('And here?')).toEqual({ text: 'And here?' })
    await expect(chat(page)).toContainText('Then I do not know where you are.')

    // The chat keeps the page with each message, and shows none of them, also when it is loaded again.
    const kept = (await (await request.get('/api/agent/chats')).json()) as { id: string }[]
    const messages = ((await (await request.get(`/api/agent/chats/${kept[0].id}`)).json()) as {
      messages: { role: string; page: { address: string } | null }[]
    }).messages
    expect(messages.filter((each) => each.role === 'User').map((each) => each.page?.address ?? null)).toEqual([
      '/reference-data/countries?tab=rows',
      '/administration/agents',
      null,
    ])
    await page.reload()
    await expect(written).toHaveText(['You wrote: What does this hold?', 'You wrote: And what is this?', 'You wrote: And here?'])
    await expect(chat(page)).not.toContainText('Reference Data')
  })
})

test.describe('an answer that looks things up', () => {
  test.use(
    answering(
      { says: 'Let me look.', calls: [{ tool: 'list_tools', input: {} }] },
      {
        calls: [
          { tool: 'use_tool', input: { tool: 'reference_rows', input: { id: 'countries', sort: 'code' } } },
          { tool: 'use_tool', input: { tool: 'reference_get', input: { id: 'nothing' } } },
        ],
      },
      { says: 'There are **two** countries: Denmark and Norway.' },
    ),
  )

  test('shows each tool the agent used, with what it was given and what it came to', async ({ page, request }) => {
    await offer(request)
    const created = await request.post('/api/references', {
      data: {
        id: 'countries',
        columns: [
          { name: 'code', dataKind: 'String', isNullable: false },
          { name: 'label', dataKind: 'String' },
        ],
        keyColumns: ['code'],
      },
    })
    expect(created.status(), await created.text()).toBe(201)
    const added = await request.post('/api/references/countries/rows', {
      data: { rows: [{ code: 'NO', label: 'Norway' }, { code: 'DK', label: 'Denmark' }] },
    })
    expect(added.status(), await added.text()).toBe(200)

    await page.goto('/reference-data')
    await agentButton(page).click()
    await draft(page).fill('Which countries are there?')
    await draft(page).press('Enter')
    await expect(chat(page)).toContainText('There are two countries: Denmark and Norway.')

    // Each round of the answer is in the chat: what the agent said, and under it the tools it used.
    const lookups = chat(page).getByRole('list', { name: 'What the agent used' })
    await expect(lookups).toHaveCount(2)
    await expect(lookups.first().locator('summary')).toHaveText(/list_tools\s*done/)
    const used = lookups.last().locator('details')
    await expect(used).toHaveCount(2)
    await expect(used.first().locator('summary')).toHaveText(/reference_rows\s*\{"id":"countries","sort":"code"\}\s*done/)
    await expect(used.last().locator('summary')).toHaveText(/reference_get\s*\{"id":"nothing"\}\s*refused/)

    // Opened, a line says what the tool does and shows what the deployment answered, which is what the agent read.
    await expect(used.first().locator('pre')).toBeHidden()
    await used.first().locator('summary').click()
    await expect(used.first()).toContainText('Reads a page of the rows of one reference')
    await expect(used.first().locator('pre')).toContainText('"rows":[["DK","Denmark"],["NO","Norway"]]')
    await used.last().locator('summary').click()
    await expect(used.last().locator('pre')).toHaveText("Reference 'nothing' does not exist.")

    // What the tools came to is no message of its own: the chat has what was written and what the agent said.
    await expect(chat(page).locator('> li')).toHaveCount(4)
    await page.reload()
    await expect(chat(page).getByRole('list', { name: 'What the agent used' })).toHaveCount(2)
    await expect(chat(page).locator('strong')).toHaveText('two')
  })
})

test.describe('a change the agent proposes', () => {
  const finland = { tool: 'reference_add_rows', input: { id: 'countries', rows: [{ code: 'FI', label: 'Finland' }] } }
  const description = { tool: 'reference_set_description', input: { id: 'countries', description: 'The countries we sell in.' } }
  test.use(
    answering(
      { says: 'I will add Finland.', calls: [{ tool: 'use_tool', input: finland }] },
      { says: 'I have proposed adding Finland.' },
      { says: 'Finland is in. I will describe the reference next.', calls: [{ tool: 'use_tool', input: description }] },
      { says: 'I have proposed a description.' },
      { says: 'Both are done.' },
      { calls: [{ tool: 'use_tool', input: { tool: 'reference_drop', input: { id: 'countries' } } }] },
      { says: 'I have proposed dropping it.' },
      { says: 'Then it stays.' },
    ),
  )

  test('changes nothing until its user confirms it, is then made as theirs, and the agent goes on', async ({ page, request }) => {
    test.slow()
    await offer(request)
    const created = await request.post('/api/references', {
      data: {
        id: 'countries',
        columns: [
          { name: 'code', dataKind: 'String', isNullable: false },
          { name: 'label', dataKind: 'String' },
        ],
        keyColumns: ['code'],
      },
    })
    expect(created.status(), await created.text()).toBe(201)
    await request.post('/api/references/countries/rows', { data: { rows: [{ code: 'NO', label: 'Norway' }] } })
    const rowsOf = async () =>
      ((await (await request.get('/api/references/countries/rows?sort=code')).json()) as { rows: string[][] }).rows.map((row) => row[1])

    // The page of the reference is open beside the chat.
    await page.goto('/reference-data/countries?tab=rows')
    await expect(page.getByRole('cell', { name: 'Norway' })).toBeVisible()
    await agentButton(page).click()
    await draft(page).fill('Add Finland, and describe the reference.')
    await draft(page).press('Enter')

    // The agent proposed, and nothing is changed: the chat holds the change as a card, for its user to decide.
    const adding = chat(page).getByRole('group', { name: 'Proposed change: reference_add_rows' })
    await expect(adding).toContainText('Adds rows to a reference.')
    await expect(adding.locator('pre')).toContainText('"label": "Finland"')
    await expect(adding).toContainText('Nothing is changed until you confirm.')
    await expect(chat(page)).toContainText('I have proposed adding Finland.')
    expect(await rowsOf()).toEqual(['Norway'])

    // Its user looks it over and confirms it, saying why. It is made as their own, and the page beside the chat shows it.
    await adding.getByRole('button', { name: 'Review and confirm' }).click()
    const confirming = page.getByRole('dialog', { name: 'Confirm: reference_add_rows' })
    await expect(confirming).toContainText('Confirmed, it is made as your own, under your name.')
    await expect(confirming.locator('pre')).toContainText('"code": "FI"')
    await confirming.getByLabel('Why').fill('Asked for by sales')
    await confirming.getByRole('button', { name: 'Confirm and make the change' }).click()
    await expect(confirming).toBeHidden()
    await expect(adding.getByRole('status')).toHaveText('You confirmed this, and it was made.')
    await expect(adding.getByRole('button')).toHaveCount(0)
    await expect(page.getByRole('cell', { name: 'Finland' })).toBeVisible()
    expect(await rowsOf()).toEqual(['Finland', 'Norway'])
    const changes = await (await request.get('/api/references/countries/changes?limit=1')).text()
    expect(changes).toContain('e2e_admin')
    expect(changes).toContain('Asked for by sales')

    // The agent goes on by itself with the next step, which is another proposal.
    await expect(chat(page)).toContainText('Finland is in. I will describe the reference next.')
    const describing = chat(page).getByRole('group', { name: 'Proposed change: reference_set_description' })
    await expect(chat(page)).toContainText('I have proposed a description.')

    // This one the deployment can lay out before it is made: the dialog the pages confirm a change with shows its steps.
    await describing.getByRole('button', { name: 'Review and confirm' }).click()
    const planned = page.getByRole('dialog', { name: 'Confirm: reference_set_description' })
    await expect(planned).toContainText('What this will do')
    await expect(planned.locator('ol.steps li')).not.toHaveCount(0)
    await planned.getByLabel('Why').fill('So that people know what it is')
    await planned.getByRole('button', { name: 'Confirm and make the change' }).click()
    await expect(planned).toBeHidden()
    await expect(describing.getByRole('status')).toHaveText('You confirmed this, and it was made.')
    await expect(chat(page)).toContainText('Both are done.')
    const reference = await (await request.get('/api/references/countries')).json()
    expect(reference.description).toBe('The countries we sell in.')
    const history = await (await request.get('/api/references/countries/definition-changes')).json()
    expect(history[0]).toMatchObject({ kind: 'DescriptionChanged', changedBy: 'e2e_admin', comment: 'So that people know what it is' })

    // A proposal that is dismissed changes nothing, and the agent is told and goes on.
    await draft(page).fill('Now drop the reference.')
    await draft(page).press('Enter')
    const dropping = chat(page).getByRole('group', { name: 'Proposed change: reference_drop' })
    await expect(chat(page)).toContainText('I have proposed dropping it.')
    await dropping.getByRole('button', { name: 'Dismiss' }).click()
    await expect(dropping).toContainText('You dismissed this. Nothing was changed.')
    await expect(chat(page)).toContainText('Then it stays.')
    expect((await request.get('/api/references/countries')).status()).toBe(200)

    // What was decided is not shown as something its user wrote, and the cards say what became of each when the page is loaded again.
    await expect(chat(page).locator('> li.from-user')).toHaveCount(2)
    await page.reload()
    await expect(adding.getByRole('status')).toHaveText('You confirmed this, and it was made.')
    await expect(describing.getByRole('status')).toHaveText('You confirmed this, and it was made.')
    await expect(dropping).toContainText('You dismissed this. Nothing was changed.')
    await expect(chat(page).getByRole('button', { name: 'Review and confirm' })).toHaveCount(0)
  })
})

test.describe('a change the agent proposes to data sources', () => {
  test.use(
    answering(
      { calls: [{ tool: 'use_tool', input: { tool: 'data_source_create', input: { id: 'erp', description: 'The ERP system.' } } }] },
      { says: 'I have proposed creating the source.' },
      { says: 'The source is there.' },
      { calls: [{ tool: 'use_tool', input: { tool: 'data_source_set_description', input: { id: 'erp', description: 'Orders and customers.' } } }] },
      { says: 'I have proposed another description.' },
      { says: 'It is described.' },
    ),
  )

  test('is asked why only where the deployment keeps why, and shows on the page beside the chat once it is made', async ({
    page,
    request,
  }) => {
    test.slow()
    await offer(request)
    await page.goto('/data-sources')
    await agentButton(page).click()
    await draft(page).fill('Create a source for the ERP system.')
    await draft(page).press('Enter')

    // Creating a source keeps no reason, as on the page, so whoever confirms it is not asked for one.
    const creating = chat(page).getByRole('group', { name: 'Proposed change: data_source_create' })
    await expect(creating).toContainText('Creates a data source')
    await expect(chat(page)).toContainText('I have proposed creating the source.')
    expect((await request.get('/api/data-sources/erp')).status()).toBe(404)
    await creating.getByRole('button', { name: 'Review and confirm' }).click()
    const confirming = page.getByRole('dialog', { name: 'Confirm: data_source_create' })
    await expect(confirming.locator('ol.steps li')).not.toHaveCount(0)
    await expect(confirming.getByLabel('Why')).toHaveCount(0)
    await confirming.getByRole('button', { name: 'Confirm and make the change' }).click()
    await expect(confirming).toBeHidden()
    await expect(creating.getByRole('status')).toHaveText('You confirmed this, and it was made.')
    await expect(chat(page)).toContainText('The source is there.')

    // The page beside the chat has the source without being loaded again: its tree finds it.
    const tree = page.getByRole('complementary', { name: 'Connections, sources, and datasets' })
    await tree.getByRole('searchbox', { name: 'Find a connection, source, or dataset' }).fill('erp')
    await expect(tree.getByRole('link', { name: /^erp/ })).toBeVisible()

    // A description keeps why it was changed, so that is asked, and kept under the user's name.
    await draft(page).fill('Describe it better.')
    await draft(page).press('Enter')
    const describing = chat(page).getByRole('group', { name: 'Proposed change: data_source_set_description' })
    await expect(chat(page)).toContainText('I have proposed another description.')
    await describing.getByRole('button', { name: 'Review and confirm' }).click()
    const planned = page.getByRole('dialog', { name: 'Confirm: data_source_set_description' })
    await planned.getByLabel('Why').fill('It holds more than orders')
    await planned.getByRole('button', { name: 'Confirm and make the change' }).click()
    await expect(planned).toBeHidden()
    await expect(chat(page)).toContainText('It is described.')
    const revisions = await (await request.get('/api/data-sources/erp/descriptions')).json()
    expect(revisions[0]).toMatchObject({ description: 'Orders and customers.', changedBy: 'e2e_admin', comment: 'It holds more than orders' })
  })
})

test.describe('a change the agent proposes to a transformation', () => {
  const narrowed = {
    id: 'sales',
    name: 'Sales',
    sql: 'SELECT order_id FROM source_erp.orders',
    columns: [{ name: 'order_id', dataKind: 'Int64' }],
    mergeKeyColumns: ['order_id'],
  }
  test.use(
    answering(
      { calls: [{ tool: 'use_tool', input: { tool: 'transformation_try_sql', input: { sql: narrowed.sql, limit: 5 } } }] },
      { says: 'It returns two orders.', calls: [{ tool: 'use_tool', input: { tool: 'transformation_change', input: narrowed } }] },
      { says: 'I have proposed the change. It clears the table.' },
      { says: 'The transformation is changed.' },
      { calls: [{ tool: 'use_tool', input: { tool: 'transformation_remove', input: { id: 'sales' } } }] },
      { says: 'I have proposed removing it.' },
      { says: 'It is removed.' },
    ),
  )

  test('says what it costs, which its user accepts by confirming, and asks for the ID of what is removed for good', async ({
    app,
    page,
    request,
  }) => {
    test.slow()
    await offer(request)
    sql(
      readEnvironment(),
      `CREATE SCHEMA landed;
       CREATE TABLE landed.orders (order_id bigint PRIMARY KEY, amount numeric(12, 2));
       INSERT INTO landed.orders VALUES (1, 10.50), (2, 20.00);`,
      app.database,
    )
    expect((await request.post('/api/data-sources', { data: { id: 'erp' } })).status()).toBe(201)
    const registered = await request.post('/api/data-sources/erp/datasets', {
      data: { id: 'orders', backingRelation: { schema: 'landed', name: 'orders' }, columns: ['order_id', 'amount'] },
    })
    expect(registered.status(), await registered.text()).toBe(201)
    const made = await request.post('/api/transformations', {
      data: {
        id: 'sales',
        name: 'Sales',
        sql: 'SELECT order_id, amount FROM source_erp.orders',
        columns: [
          { name: 'order_id', dataKind: 'Int64' },
          { name: 'amount', dataKind: 'Decimal', precision: 12, scale: 2 },
        ],
        mergeKeyColumns: ['order_id'],
      },
    })
    expect(made.status(), await made.text()).toBe(201)
    const run = (await (await request.post('/api/refreshes', { data: { all: true } })).json()) as { id: string }
    await expect.poll(async () => (await (await request.get(`/api/refreshes/${run.id}`)).json()).status).toBe('Succeeded')

    await page.goto('/data-transformation')
    await agentButton(page).click()
    await draft(page).fill('Sales only needs the order IDs.')
    await draft(page).press('Enter')

    // Trying SQL changes nothing, so it is shown as a tool the agent used, and nothing is asked of its user.
    const used = chat(page).getByRole('list', { name: 'What the agent used' }).first().locator('details')
    await expect(used.locator('summary')).toHaveText(/transformation_try_sql/)
    await expect(used.locator('summary')).toHaveText(/done/)

    // The change would clear the table. The dialog says so, and confirming there accepts it.
    const changing = chat(page).getByRole('group', { name: 'Proposed change: transformation_change' })
    await expect(chat(page)).toContainText('I have proposed the change. It clears the table.')
    await changing.getByRole('button', { name: 'Review and confirm' }).click()
    const confirming = page.getByRole('dialog', { name: 'Confirm: transformation_change' })
    await expect(confirming.getByRole('alert')).toContainText('This change costs more than was asked for.')
    await expect(confirming.getByRole('alert')).toContainText('Its table is cleared')
    await confirming.getByLabel('Why').fill('The amounts are kept elsewhere')
    await confirming.getByRole('button', { name: 'Confirm, accept what it costs, and make the change' }).click()
    await expect(confirming).toBeHidden()
    await expect(changing.getByRole('status')).toHaveText('You confirmed this, and it was made.')
    await expect(chat(page)).toContainText('The transformation is changed.')
    const sales = await (await request.get('/api/transformations/sales')).json()
    expect(sales.columns.map((column: { name: string }) => column.name)).toEqual(['order_id'])
    expect(sales.cleared).toMatchObject({ by: 'e2e_admin' })

    // Removing a transformation takes its table away for good, so its ID is typed to confirm it.
    await draft(page).fill('Remove it altogether.')
    await draft(page).press('Enter')
    const removing = chat(page).getByRole('group', { name: 'Proposed change: transformation_remove' })
    await expect(chat(page)).toContainText('I have proposed removing it.')
    await removing.getByRole('button', { name: 'Review and confirm' }).click()
    const sure = page.getByRole('dialog', { name: 'Confirm: transformation_remove' })
    const confirm = sure.getByRole('button', { name: 'Confirm and make the change' })
    await expect(sure.getByLabel('Why')).toHaveCount(0)
    await expect(confirm).toBeDisabled()
    await sure.getByLabel(/Type sales to confirm/).fill('sales')
    await confirm.click()
    await expect(sure).toBeHidden()
    await expect(chat(page)).toContainText('It is removed.')
    expect((await request.get('/api/transformations/sales')).status()).toBe(404)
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
