import type { Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// The agent's settings, under Agents on the Administration page: whether an agent is offered,
// which providers may answer for it, each with its models and the secret that holds its key,
// which model is the default, and how often an answer may use its tools. No test here has a
// provider asked: where the page tries one, the test answers in the provider's place.

/** What the tests keep as the provider's key. It lets nobody in anywhere. */
const key = 'sk-ant-only-for-the-browser-tests'

/** The section of the Administration page for the agent. */
const agents = (page: Page) => page.getByRole('region', { name: 'Agents', exact: true })

/** The form under Agents. */
const form = (page: Page) => page.locator('.agent-card')

/** What the form says of Claude: whether it is allowed, its key, and its models. */
const claude = (page: Page) => form(page).getByRole('group', { name: 'Claude, by Anthropic' })

/** The box that holds the name of one of Claude's models, by the number of its row. */
const model = (page: Page, row: number) => claude(page).getByRole('textbox', { name: `Model ${row} of Claude` })

/** The list the default model is chosen from, among the models of the providers that are allowed. */
const defaultModel = (page: Page) => form(page).getByLabel('Default model')

/** The section that keeps secrets. */
const secrets = (page: Page) => page.locator('section[aria-labelledby="secrets"]')

test('an agent is allowed a provider with a named key and its models, and is offered once that is saved', async ({
  app,
  page,
  request,
}) => {
  const kept = await request.put('/api/administration/secrets/claude_key', { data: { value: key } })
  expect(kept.status(), await kept.text()).toBe(200)
  await page.goto('/administration/agents')

  // A deployment that was given nothing offers no agent, allows no provider, and has nothing to save.
  await expect(page).toHaveTitle('Agents · Administration · AbcDw')
  await expect(agents(page)).toContainText("So far the agent reads what the warehouse holds for a user")
  await expect(form(page).getByLabel('Offer the agent to the users')).not.toBeChecked()
  await expect(claude(page).getByLabel('Allow Claude, by Anthropic')).not.toBeChecked()
  await expect(claude(page).getByLabel('Key')).toHaveCount(0)
  await expect(form(page).getByLabel('Most tool rounds in one answer')).toHaveValue('200')
  await expect(form(page).getByRole('button', { name: 'Save' })).toBeDisabled()
  await expect(form(page)).toContainText('What the agent reads for a user is sent to the provider')

  // The provider brings the model it suggests, as the default. Offered without a key, the agent cannot be saved.
  await claude(page).getByLabel('Allow Claude, by Anthropic').check()
  await expect(model(page, 1)).toHaveValue('claude-opus-5-5')
  await expect(defaultModel(page).locator('option')).toHaveText(['Choose a model', 'claude-opus-5-5 (Claude)'])
  await expect(defaultModel(page)).toHaveValue('Claude:1')
  await expect(claude(page).locator('.agent-model .badge')).toHaveText(['Default'])
  await form(page).getByLabel('Offer the agent to the users').check()

  // What keeps the settings from being saved is said beside Save, and at the field it is about.
  await expect(form(page).getByRole('alert')).toContainText('The settings cannot be saved yet.')
  await expect(form(page).getByRole('alert').getByRole('listitem')).toHaveText([
    'Choose the key of Claude, by Anthropic, or do not allow it.',
  ])
  await expect(claude(page)).toContainText('An agent that is offered has the key of each provider it allows.')
  await expect(form(page).getByRole('button', { name: 'Save' })).toBeDisabled()
  await expect(claude(page).getByRole('button', { name: 'Try model 1 of Claude' })).toBeDisabled()

  // The key is named, never typed: the list holds the secrets there are.
  await claude(page).getByLabel('Key').selectOption('claude_key')
  await expect(form(page).getByRole('alert')).toHaveCount(0)
  await expect(claude(page).getByRole('button', { name: 'Try model 1 of Claude' })).toBeEnabled()
  await form(page).getByRole('button', { name: 'Save' }).click()

  const saving = page.getByRole('dialog', { name: "Change the agent's settings" })
  await expect(saving).toContainText('The agent is offered to the users from now on')
  await expect(saving).toContainText('Insert 1 row into table agent_registry.settings_revision')
  await expect(saving).not.toContainText(key)
  await saving.getByLabel('Why').fill('For the pilot with the finance team')
  await saving.getByRole('button', { name: 'Save' }).click()
  await expect(saving).toBeHidden()

  await expect(form(page).getByText(/Last changed .* by e2e_admin/)).toBeVisible()
  await expect(form(page).getByRole('button', { name: 'Save' })).toBeDisabled()
  await expect(page.locator('body')).not.toContainText(key)
  const read = await request.get('/api/administration/agent')
  expect(await read.json()).toMatchObject({
    isEnabled: true,
    providers: [{ kind: 'Claude', secret: 'claude_key', models: ['claude-opus-5-5'] }],
    default: { provider: 'Claude', model: 'claude-opus-5-5' },
    maxRounds: 200,
    changedBy: 'e2e_admin',
  })
  expect(await read.text()).not.toContain(key)
  expect(sql(readEnvironment(), 'SELECT comment FROM agent_registry.settings_revision', app.database)).toBe(
    'For the pilot with the finance team',
  )

  // The secret says that the agent names it, and stays while it does.
  await page.getByRole('complementary', { name: 'Sections of Administration' }).getByRole('link', { name: 'Secrets' }).click()
  const row = secrets(page).locator('tbody tr', { hasText: 'claude_key' })
  await expect(row).toContainText("The agent, as a provider's key")
  await expect(row.getByRole('button', { name: 'Delete secret claude_key' })).toBeDisabled()
  await row.getByRole('link', { name: 'agent' }).click()
  await expect(page).toHaveURL(/\/administration\/agents$/)

  // What was changed and not saved is discarded, and the form says what is kept again.
  await model(page, 1).fill('claude-sonnet-5-5')
  await form(page).getByLabel('Offer the agent to the users').uncheck()
  await form(page).getByRole('button', { name: 'Discard changes' }).click()
  await expect(model(page, 1)).toHaveValue('claude-opus-5-5')
  await expect(form(page).getByLabel('Offer the agent to the users')).toBeChecked()

  // A provider is allowed several models, each once, and any of them can be the default.
  await claude(page).getByRole('button', { name: 'Add a model' }).click()
  await model(page, 2).fill('claude-opus-5-5')
  await expect(claude(page)).toContainText('The model claude-opus-5-5 is listed twice. A model is listed once.')
  await expect(form(page).getByRole('button', { name: 'Save' })).toBeDisabled()
  await model(page, 2).fill('claude sonnet')
  await expect(claude(page)).toContainText('The name of a model has no blank in it.')
  await expect(form(page).getByRole('alert').getByRole('listitem')).toHaveText([
    'Claude, by Anthropic: The name of a model has no blank in it.',
  ])
  await expect(defaultModel(page).locator('option')).toHaveText(['Choose a model', 'claude-opus-5-5 (Claude)'])
  await model(page, 2).fill('claude-sonnet-5-5')
  await expect(form(page).getByRole('alert')).toHaveCount(0)
  await defaultModel(page).selectOption({ label: 'claude-sonnet-5-5 (Claude)' })
  await expect(claude(page).locator('.agent-model').nth(1)).toContainText('Default')

  // How often an answer may use its tools is a number in its range.
  await form(page).getByLabel('Most tool rounds in one answer').fill('0')
  await expect(form(page)).toContainText('A whole number from 1 to 1,000.')
  await expect(form(page).getByRole('button', { name: 'Save' })).toBeDisabled()
  await form(page).getByLabel('Most tool rounds in one answer').fill('50')

  // Auto mode is not allowed until the deployment says so.
  await expect(form(page).getByLabel('Allow auto mode')).not.toBeChecked()
  await form(page).getByLabel('Allow auto mode').check()
  await expect(form(page)).toContainText('the agent makes every change at once, under their name, without asking first')
  await form(page).getByRole('button', { name: 'Save' }).click()
  await expect(saving).toContainText('The agent stays offered to the users')
  await saving.getByRole('button', { name: 'Save' }).click()
  await expect(saving).toBeHidden()
  expect(await (await request.get('/api/administration/agent')).json()).toMatchObject({
    isEnabled: true,
    providers: [{ kind: 'Claude', secret: 'claude_key', models: ['claude-opus-5-5', 'claude-sonnet-5-5'] }],
    default: { provider: 'Claude', model: 'claude-sonnet-5-5' },
    maxRounds: 50,
    allowsAuto: true,
  })
  await expect(form(page).getByLabel('Allow auto mode')).toBeChecked()

  // A model that is taken away is the default no longer, and an agent that is offered has one.
  await claude(page).getByRole('button', { name: 'Remove model 2 of Claude' }).click()
  await expect(model(page, 2)).toHaveCount(0)
  await expect(defaultModel(page)).toHaveValue('')
  await expect(form(page).getByRole('alert').getByRole('listitem')).toHaveText(['Choose the default model.'])
  await expect(form(page)).toContainText('An agent that is offered has a default model.')
  await form(page).getByRole('button', { name: 'Discard changes' }).click()
  await expect(defaultModel(page)).toHaveValue('Claude:2')
  await expect(model(page, 2)).toHaveValue('claude-sonnet-5-5')

  // No longer offered, the agent keeps what it says of its providers.
  await form(page).getByLabel('Offer the agent to the users').uncheck()
  await form(page).getByRole('button', { name: 'Save' }).click()
  await expect(saving).toContainText('The agent is no longer offered to the users. What is said of its providers is kept.')
  await saving.getByRole('button', { name: 'Save' }).click()
  await expect(saving).toBeHidden()
  await expect(form(page).getByLabel('Offer the agent to the users')).not.toBeChecked()
  await expect(claude(page).getByLabel('Key')).toHaveValue('claude_key')
  expect(await (await request.get('/api/administration/agent')).json()).toMatchObject({
    isEnabled: false,
    providers: [{ kind: 'Claude', secret: 'claude_key', models: ['claude-opus-5-5', 'claude-sonnet-5-5'] }],
    default: { provider: 'Claude', model: 'claude-sonnet-5-5' },
  })
})

test('trying a model asks for what the form says now, saved or not, and shows the answer or why there was none', async ({
  page,
  request,
}) => {
  const kept = await request.put('/api/administration/secrets/claude_key', { data: { value: key } })
  expect(kept.status(), await kept.text()).toBe(200)

  // The test answers where the host would ask the provider, so nobody is asked: first with an
  // answer, then with a refusal in the words the host passes on.
  const asked: unknown[] = []
  await page.route('**/api/administration/agent/try', async (route) => {
    asked.push(route.request().postDataJSON())
    if (asked.length === 1) {
      await route.fulfill({
        json: {
          text: 'Hello! It is good to meet you.',
          end: 'Finished',
          explanation: null,
          model: 'claude-sonnet-5-5-20261001',
          inputTokens: 1234,
          outputTokens: 12,
        },
      })
    } else {
      await route.fulfill({
        status: 409,
        contentType: 'application/problem+json',
        json: {
          title: 'The change could not be made',
          status: 409,
          detail: "Claude did not let the deployment in: Anthropic refused the key that the agent's secret holds.",
        },
      })
    }
  })

  await page.goto('/administration/agents')
  await claude(page).getByLabel('Allow Claude, by Anthropic').check()
  await model(page, 1).fill('claude-sonnet-5-5')
  await claude(page).getByLabel('Key').selectOption('claude_key')
  await expect(form(page)).toContainText('The answer is a real one, which the account of the key is charged for')
  await claude(page).getByRole('button', { name: 'Try model 1 of Claude' }).click()

  const trying = page.getByRole('dialog', { name: "Try the agent's provider" })
  await expect(trying.getByRole('status')).toHaveText('The provider answered.')
  await expect(trying).toContainText('Hello! It is good to meet you.')
  await expect(trying).toContainText('claude-sonnet-5-5-20261001')
  await expect(trying).toContainText(/1,234 read, 12 written/)
  await expect(trying).toContainText('Nothing was kept of this')
  expect(asked).toEqual([{ provider: 'Claude', model: 'claude-sonnet-5-5', secret: 'claude_key' }])
  await trying.getByRole('button', { name: 'Close' }).last().click()
  await expect(trying).toBeHidden()

  // Nothing was saved by trying: the form still has what was typed, and the deployment has no settings.
  await expect(form(page).getByRole('button', { name: 'Save' })).toBeEnabled()
  expect(await (await request.get('/api/administration/agent')).json()).toMatchObject({
    providers: [],
    default: null,
    changedAt: null,
  })

  // A provider that does not answer says why, and is asked again only when told to.
  await claude(page).getByRole('button', { name: 'Try model 1 of Claude' }).click()
  await expect(trying.getByRole('alert')).toContainText('Anthropic refused the key that the agent')
  expect(asked).toHaveLength(2)
})

test('a database that was set up before the agent was kept says so, and has the settings once it is set up again', async ({
  app,
  page,
}) => {
  sql(readEnvironment(), 'DROP SCHEMA agent_registry CASCADE', app.database)
  await page.goto('/administration/agents')

  await expect(agents(page).getByText('The settings of the agent are kept in the database, which is not set up for them yet.')).toBeVisible()
  await expect(form(page)).toHaveCount(0)

  // The secrets are listed as they were: none of them is the agent's.
  await page.getByRole('complementary', { name: 'Sections of Administration' }).getByRole('link', { name: 'Secrets' }).click()
  await expect(secrets(page).getByText('There is no secret yet.')).toBeVisible()

  await page.goto('/administration/agents')
  await agents(page).getByRole('link', { name: 'Engine' }).click()
  await expect(page).toHaveURL(/\/administration\/engine$/)
  await page.getByRole('button', { name: 'Set up the database' }).click()
  await page.getByRole('dialog', { name: 'Set up the database' }).getByRole('button', { name: 'Set up the database' }).click()
  await page.getByRole('complementary', { name: 'Sections of Administration' }).getByRole('link', { name: 'Agents' }).click()

  await expect(claude(page).getByLabel('Allow Claude, by Anthropic')).toBeVisible()
  await expect(form(page).getByLabel('Offer the agent to the users')).not.toBeChecked()
})
