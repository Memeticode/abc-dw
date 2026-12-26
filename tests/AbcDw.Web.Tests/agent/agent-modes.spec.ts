import type { APIRequestContext, Page } from '@playwright/test'
import { expect, signedOut, test } from '../support/app.ts'
import { requestHeader } from '../support/environment.ts'

// What a chat is set to in the agent's panel: the mode it is in, manual or auto, and the model
// that answers it. No test here has a provider asked: the test's host answers from a script,
// in the provider's place, and has one provider, which stands where Claude does.

/** The key the tests keep for the provider. It lets nobody in anywhere. */
const key = 'sk-ant-only-for-the-browser-tests'

/** The settings of a host that answers for the agent from a script: each answer in turn, whatever is asked. */
const answering = (...answers: object[]) => ({ hostSettings: { AbcDw__Agent__Script: JSON.stringify(answers) } })

/** The button at the foot of the navigation that opens and closes the panel. */
const agentButton = (page: Page) =>
  page.getByRole('navigation', { name: 'Features' }).getByRole('button', { name: 'Agent', exact: true })

/** The panel of the agent. */
const panel = (page: Page) => page.getByRole('complementary', { name: 'Agent', exact: true })

/** What was said in the chat that is open. */
const chat = (page: Page) => panel(page).getByRole('log')

/** The box to write to the agent in. */
const draft = (page: Page) => panel(page).getByLabel('Write to the agent')

/** The form the box to write in stands in, whose upper edge is marked while the chat is in auto mode. */
const writing = (page: Page) => panel(page).locator('form.agent-write')

/** The list to choose the mode of the chat from. */
const modePicker = (page: Page) => panel(page).getByLabel('Mode', { exact: true })

/** The list to choose the provider of the model that answers the chat from. */
const providerPicker = (page: Page) => panel(page).getByLabel('Provider', { exact: true })

/** The list to choose the model that answers the chat from, among those of its provider. */
const modelPicker = (page: Page) => panel(page).getByLabel('Model', { exact: true })

/** Keeps a key and offers the agent with it, through the API: with these models of Claude, the first as the default, and auto mode allowed or not. */
async function offer(request: APIRequestContext, { models = ['claude-opus-5-5'], allowsAuto = false } = {}) {
  const kept = await request.put('/api/administration/secrets/claude_key', { data: { value: key } })
  expect(kept.status(), await kept.text()).toBe(200)
  const set = await request.put('/api/administration/agent', {
    data: {
      isEnabled: true,
      providers: [{ kind: 'Claude', secret: 'claude_key', models }],
      default: { provider: 'Claude', model: models[0] },
      allowsAuto,
    },
  })
  expect(set.status(), await set.text()).toBe(200)
}

/** The chat the user has, as the API reads it: these tests have one. */
async function theChat(request: APIRequestContext) {
  const chats = (await (await request.get('/api/agent/chats')).json()) as { id: string }[]
  expect(chats).toHaveLength(1)
  return (await (await request.get(`/api/agent/chats/${chats[0].id}`)).json()) as {
    mode: string
    model: { provider: string; model: string } | null
  }
}

test.describe('a chat in auto mode', () => {
  const adding = (code: string, label: string) => ({
    tool: 'use_tool',
    input: { tool: 'reference_add_rows', input: { id: 'countries', rows: [{ code, label }] } },
  })
  test.use(
    answering(
      { says: 'I will add Finland.', calls: [adding('FI', 'Finland')] },
      { says: 'Finland is in.' },
      { says: 'I will add Sweden.', calls: [adding('SE', 'Sweden')] },
      { says: 'I have proposed adding Sweden.' },
    ),
  )

  test('has its changes made by the agent at once, says so, and proposes them again once it is back in manual mode', async ({
    page,
    request,
  }) => {
    test.slow()
    await offer(request, { allowsAuto: true })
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

    // The page of the reference is open beside the chat. A chat starts in manual mode, and with one model there is none to choose.
    await page.goto('/reference-data/countries?tab=rows')
    await expect(page.getByRole('cell', { name: 'Norway' })).toBeVisible()
    await agentButton(page).click()
    await expect(modePicker(page)).toHaveValue('Manual')
    await expect(modePicker(page).locator('option')).toHaveText(['Manual', 'Auto'])
    await expect(modelPicker(page)).toHaveCount(0)
    await expect(panel(page)).toContainText('propose changes to them, which are made only when you confirm them.')

    // Auto is asked about first, and says what it means. Cancelled, the chat stays as it was.
    await modePicker(page).selectOption('Auto')
    const asking = page.getByRole('dialog', { name: 'Switch this chat to auto mode' })
    await expect(asking).toContainText(
      'In auto mode the agent makes every change it decides on at once, under your name, without asking you first. That includes a change that removes something or clears a table.',
    )
    await expect(asking).toContainText('You can switch the chat back to manual mode at any time.')
    await asking.getByRole('button', { name: 'Cancel' }).click()
    await expect(asking).toBeHidden()
    await expect(modePicker(page)).toHaveValue('Manual')
    await expect(writing(page)).not.toHaveClass(/auto/)

    // Accepted, the chat is in auto mode before anything is written in it: the picker says so, the edge over the box
    // is marked, and no label stands over the box.
    await modePicker(page).selectOption('Auto')
    await asking.getByRole('button', { name: 'Switch to auto mode' }).click()
    await expect(asking).toBeHidden()
    await expect(modePicker(page)).toHaveValue('Auto')
    await expect(writing(page)).toHaveClass(/auto/)
    await expect(panel(page)).not.toContainText('The agent makes changes under your name without asking.')
    await expect(panel(page)).toContainText('This chat is in auto mode, so it makes each change at once, under your name, without asking you first.')
    expect(await (await request.get('/api/agent/chats')).json()).toHaveLength(0)

    // What was chosen for a chat that is not started yet stays while the panel is closed, and when the page is loaded again.
    await panel(page).getByRole('button', { name: 'Close the agent' }).click()
    await expect(panel(page)).toHaveCount(0)
    await agentButton(page).click()
    await expect(modePicker(page)).toHaveValue('Auto')
    await page.reload()
    await expect(modePicker(page)).toHaveValue('Auto')
    await expect(writing(page)).toHaveClass(/auto/)
    await expect(panel(page)).not.toContainText('The agent makes changes under your name without asking.')

    // The agent makes the change itself: nothing is proposed, and the chat holds what was made as a card with nothing to decide.
    await draft(page).fill('Add Finland.')
    await draft(page).press('Enter')
    await expect(chat(page)).toContainText('Finland is in.')
    const made = chat(page).getByRole('group', { name: 'Made automatically: reference_add_rows' })
    await expect(made).toContainText('Made automatically')
    await expect(made).toContainText('Adds rows to a reference.')
    await expect(made.locator('pre')).toContainText('"label": "Finland"')
    await expect(made).toContainText('The agent made this change under your name, without asking, because the chat was in auto mode.')
    await expect(made.getByRole('button')).toHaveCount(0)
    await expect(chat(page).getByRole('group', { name: /^Proposed change/ })).toHaveCount(0)

    // The agent was told of the mode, which the chat says in a line that is nothing its user wrote.
    await expect(chat(page).locator('> li.agent-mode-note')).toHaveText('The agent was told that this chat is in auto mode.')
    await expect(chat(page).locator('> li.from-user')).toHaveText(['You wrote: Add Finland.'])

    // The page beside the chat shows the row without being loaded again, and it was added under the user's name.
    await expect(page.getByRole('cell', { name: 'Finland' })).toBeVisible()
    expect(await rowsOf()).toEqual(['Finland', 'Norway'])
    const changes = await (await request.get('/api/references/countries/changes?limit=1')).text()
    expect(changes).toContain('e2e_admin')
    expect(changes).toContain('Agent, auto mode')
    expect(await theChat(request)).toMatchObject({ mode: 'Auto' })

    // The list of chats marks the chat.
    await panel(page).getByRole('button', { name: 'Your chats' }).click()
    const chats = panel(page).getByRole('list', { name: 'Your chats' })
    await expect(chats.locator('.agent-chat-title')).toHaveText(['Add Finland.'])
    await expect(chats.locator('.badge')).toHaveText(['Auto'])
    await panel(page).getByRole('button', { name: 'Your chats' }).click()

    // Loaded again, the chat is as it was: in auto mode, with what was made.
    await page.reload()
    await expect(modePicker(page)).toHaveValue('Auto')
    await expect(writing(page)).toHaveClass(/auto/)
    await expect(made).toContainText('The agent made this change under your name')

    // Back to manual asks nothing, and the next change is a proposal, which changes nothing until it is confirmed.
    await modePicker(page).selectOption('Manual')
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await expect(modePicker(page)).toHaveValue('Manual')
    await expect(writing(page)).not.toHaveClass(/auto/)
    await expect.poll(async () => (await theChat(request)).mode).toBe('Manual')
    await draft(page).fill('Add Sweden.')
    await draft(page).press('Enter')
    await expect(chat(page)).toContainText('I have proposed adding Sweden.')
    const proposed = chat(page).getByRole('group', { name: 'Proposed change: reference_add_rows' })
    await expect(proposed).toContainText('Nothing is changed until you confirm.')
    await expect(proposed.getByRole('button', { name: 'Review and confirm' })).toBeEnabled()
    await expect(chat(page).locator('> li.agent-mode-note')).toHaveText([
      'The agent was told that this chat is in auto mode.',
      'The agent was told that this chat is in manual mode.',
    ])
    await expect(chat(page).getByRole('group', { name: /^Made automatically/ })).toHaveCount(1)
    expect(await rowsOf()).toEqual(['Finland', 'Norway'])
    await panel(page).getByRole('button', { name: 'Your chats' }).click()
    await expect(chats.locator('.agent-chat-title')).toHaveText(['Add Finland.'])
    await expect(chats.locator('.badge')).toHaveCount(0)
  })
})

test('the mode is chosen only where the deployment allows auto mode, and by someone whose role may change things', async ({
  app,
  browser,
  page,
  request,
}) => {
  // A deployment that does not allow auto mode offers no mode to choose, to its administrator either.
  await offer(request)
  await page.goto('/reference-data')
  await agentButton(page).click()
  await expect(draft(page)).toBeVisible()
  await expect(modePicker(page)).toHaveCount(0)
  await expect(modelPicker(page)).toHaveCount(0)

  // Allowed, it is offered to the administrator.
  await offer(request, { allowsAuto: true })
  await page.reload()
  await expect(modePicker(page)).toHaveValue('Manual')

  // A consumer changes nothing, so a chat of theirs has no mode to choose, and the deployment refuses them one.
  const added = await request.post('/api/administration/users', {
    data: { name: 'ben', role: 'Consumer', password: 'given to ben just once' },
  })
  expect(added.status(), await added.text()).toBe(201)
  const context = await browser.newContext({ baseURL: app.url, storageState: signedOut })
  const signedIn = await context.request.post('/api/session', {
    headers: requestHeader,
    data: { name: 'ben', password: 'given to ben just once' },
  })
  expect(signedIn.status(), await signedIn.text()).toBe(200)
  const chosen = await context.request.put('/api/session/password', {
    headers: requestHeader,
    data: { current: 'given to ben just once', replacement: 'what ben chose himself' },
  })
  expect(chosen.ok(), await chosen.text()).toBe(true)

  const ben = await context.newPage()
  await ben.goto('/reference-data')
  await agentButton(ben).click()
  await expect(draft(ben)).toBeVisible()
  await expect(panel(ben)).toContainText('What you write, and which page you have open, is sent to Anthropic')
  await expect(modePicker(ben)).toHaveCount(0)
  const refused = await context.request.post('/api/agent/chats', { headers: requestHeader, data: { mode: 'Auto' } })
  expect(refused.status()).toBe(409)
  expect(((await refused.json()) as { detail: string }).detail).toContain('Auto mode is for those who may change what the warehouse holds')
  await context.close()
})

test.describe('the model that answers a chat', () => {
  test.use(answering({ says: 'The second model answered.' }, { says: 'The default model answered.' }))

  test('is chosen among those the deployment allows, kept with the chat, and said to be gone once it is no longer offered', async ({
    page,
    request,
  }) => {
    test.slow()
    await offer(request, { models: ['claude-opus-5-5', 'claude-sonnet-5'] })
    await page.goto('/reference-data')
    await agentButton(page).click()

    // With two models of one provider there is a model to choose and no provider: the default, which is said to be it, or the other.
    await expect(modelPicker(page)).toHaveValue('claude-opus-5-5')
    await expect(modelPicker(page).locator('option')).toHaveText(['claude-opus-5-5 (default)', 'claude-sonnet-5'])
    await expect(providerPicker(page)).toHaveCount(0)
    await expect(modePicker(page)).toHaveCount(0)

    // A chat is started with the model that was chosen for it, and that model answers it.
    await modelPicker(page).selectOption('claude-sonnet-5')
    await draft(page).fill('Which model are you?')
    await draft(page).press('Enter')
    await expect(chat(page)).toContainText('The second model answered.')
    expect(await theChat(request)).toMatchObject({ mode: 'Manual', model: { provider: 'Claude', model: 'claude-sonnet-5' } })

    // The choice is the chat's: it is there when the page is loaded again.
    await page.reload()
    await expect(chat(page)).toContainText('The second model answered.')
    await expect(modelPicker(page)).toHaveValue('claude-sonnet-5')

    // Back to the default, and to the model again: the chat is given each at once. A chat that
    // is given the default names no model, and goes on being answered by whatever the default is.
    await modelPicker(page).selectOption('claude-opus-5-5')
    await expect(modelPicker(page)).toHaveValue('claude-opus-5-5')
    await expect.poll(async () => (await theChat(request)).model).toBeNull()
    await modelPicker(page).selectOption('claude-sonnet-5')
    await expect.poll(async () => (await theChat(request)).model).toEqual({ provider: 'Claude', model: 'claude-sonnet-5' })

    // The deployment stops allowing the model. The chat says so, and offers the choice though one model is left.
    await offer(request, { models: ['claude-opus-5-5'] })
    await page.reload()
    const gone = panel(page).getByRole('note')
    await expect(gone).toHaveText(
      'This chat is answered by the model claude-sonnet-5, which is no longer offered here. Choose another model for it, under the box you write in, before you write on.',
    )
    await expect(modelPicker(page).locator('option')).toHaveText(['claude-opus-5-5 (default)', 'claude-sonnet-5 (no longer offered)'])
    await expect(modelPicker(page)).toHaveValue('claude-sonnet-5')

    // Written to all the same, it is not answered, and the deployment says why.
    await draft(page).fill('Are you still there?')
    await draft(page).press('Enter')
    await expect(panel(page).getByRole('alert')).toHaveText(
      "This chat is answered by the model 'claude-sonnet-5' of Claude, which this deployment no longer allows. Choose another model for the chat.",
    )
    await expect(draft(page)).toHaveValue('Are you still there?')
    await expect(chat(page).locator('> li.from-user')).toHaveCount(1)

    // Given the default, the chat is answered again, and with one model left there is nothing more to choose.
    await modelPicker(page).selectOption('claude-opus-5-5')
    await expect(gone).toHaveCount(0)
    await expect(modelPicker(page)).toHaveCount(0)
    await panel(page).getByRole('button', { name: 'Send' }).click()
    await expect(chat(page)).toContainText('The default model answered.')
    expect((await theChat(request)).model).toBeNull()
  })
})

test('who answers is chosen in two steps, a provider and one of its models, and stays chosen while the panel is closed', async ({
  page,
  request,
}) => {
  // A host that answers from no script can ask Claude and OpenAI. Nothing is written here, so neither is asked.
  for (const name of ['claude_key', 'openai_key']) {
    const kept = await request.put(`/api/administration/secrets/${name}`, { data: { value: key } })
    expect(kept.status(), await kept.text()).toBe(200)
  }

  const set = await request.put('/api/administration/agent', {
    data: {
      isEnabled: true,
      providers: [
        { kind: 'Claude', secret: 'claude_key', models: ['claude-opus-5-5', 'claude-sonnet-5-5'] },
        { kind: 'OpenAI', secret: 'openai_key', models: ['gpt-6.3-astra', 'gpt-6.2-sol'] },
      ],
      default: { provider: 'Claude', model: 'claude-opus-5-5' },
    },
  })
  expect(set.status(), await set.text()).toBe(200)
  await page.goto('/reference-data')
  await agentButton(page).click()

  // A chat is answered by the default model until another is chosen: its provider, and of that provider's models the default.
  await expect(providerPicker(page).locator('option')).toHaveText(['Claude', 'OpenAI'])
  await expect(providerPicker(page)).toHaveValue('Claude')
  await expect(modelPicker(page).locator('option')).toHaveText(['claude-opus-5-5 (default)', 'claude-sonnet-5-5'])
  await expect(modelPicker(page)).toHaveValue('claude-opus-5-5')
  await expect(panel(page)).toContainText('What you write, and which page you have open, is sent to Anthropic, which answers for the agent.')

  // Another provider is chosen with the first of its models, and the models to choose from are that provider's.
  await providerPicker(page).selectOption('OpenAI')
  await expect(modelPicker(page).locator('option')).toHaveText(['gpt-6.3-astra', 'gpt-6.2-sol'])
  await expect(modelPicker(page)).toHaveValue('gpt-6.3-astra')
  await modelPicker(page).selectOption('gpt-6.2-sol')
  await expect(panel(page)).toContainText('What you write, and which page you have open, is sent to OpenAI, which answers for the agent.')

  // What was chosen stays while the panel is closed, and when the page is loaded again.
  await panel(page).getByRole('button', { name: 'Close the agent' }).click()
  await expect(panel(page)).toHaveCount(0)
  await agentButton(page).click()
  await expect(providerPicker(page)).toHaveValue('OpenAI')
  await expect(modelPicker(page)).toHaveValue('gpt-6.2-sol')
  await page.reload()
  await expect(providerPicker(page)).toHaveValue('OpenAI')
  await expect(modelPicker(page)).toHaveValue('gpt-6.2-sol')

  // Back at the provider of the default, its model is the default.
  await providerPicker(page).selectOption('Claude')
  await expect(modelPicker(page)).toHaveValue('claude-opus-5-5')

  // A new chat that is asked for starts as any does, whatever was chosen for the one before.
  await providerPicker(page).selectOption('OpenAI')
  await panel(page).getByRole('button', { name: 'New chat' }).click()
  await expect(providerPicker(page)).toHaveValue('Claude')
  await expect(modelPicker(page)).toHaveValue('claude-opus-5-5')
  expect(await (await request.get('/api/agent/chats')).json()).toHaveLength(0)
})
