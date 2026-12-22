import type { Page } from '@playwright/test'
import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// The agent's settings, under Agents on the Administration page: whether an agent is offered,
// which provider answers for it, with which model, and the secret that holds its key. No test
// here has a provider asked: where the page tries one, the test answers in the provider's place.

/** What the tests keep as the provider's key. It lets nobody in anywhere. */
const key = 'sk-ant-only-for-the-browser-tests'

/** The section of the Administration page for the agent. */
const agents = (page: Page) => page.getByRole('region', { name: 'Agents', exact: true })

/** The form under Agents. */
const form = (page: Page) => page.locator('.agent-card')

/** The section that keeps secrets. */
const secrets = (page: Page) => page.locator('section[aria-labelledby="secrets"]')

test('an agent is given a provider, a model, and a named key, and is offered once that is saved', async ({
  app,
  page,
  request,
}) => {
  const kept = await request.put('/api/administration/secrets/claude_key', { data: { value: key } })
  expect(kept.status(), await kept.text()).toBe(200)
  await page.goto('/administration/agents')

  // A deployment that was given nothing offers no agent, and has nothing to save or to try.
  await expect(page).toHaveTitle('Agents · Administration · AbcDw')
  await expect(agents(page)).toContainText("So far the agent reads the deployment's reference data and its data sources for a user")
  await expect(form(page).getByLabel('Offer the agent to the users')).not.toBeChecked()
  await expect(form(page).getByLabel('Provider')).toHaveValue('')
  await expect(form(page).getByLabel('Model')).toBeDisabled()
  await expect(form(page).getByLabel('Key')).toBeDisabled()
  await expect(form(page).getByRole('button', { name: 'Save' })).toBeDisabled()
  await expect(form(page).getByRole('button', { name: 'Try' })).toBeDisabled()
  await expect(form(page)).toContainText('What the agent reads for a user is sent to the provider')

  // The provider brings the model it suggests. Offered without a key, the agent cannot be saved.
  await form(page).getByLabel('Provider').selectOption({ label: 'Claude, by Anthropic' })
  await expect(form(page).getByLabel('Model')).toHaveValue('claude-opus-5-5')
  await form(page).getByLabel('Offer the agent to the users').check()
  await expect(form(page).getByRole('alert')).toHaveText(
    'An agent that is offered names its provider, the model that answers, and the secret that holds the key.',
  )
  await expect(form(page).getByRole('button', { name: 'Save' })).toBeDisabled()
  await expect(form(page).getByRole('button', { name: 'Try' })).toBeDisabled()

  // The key is named, never typed: the list holds the secrets there are.
  await form(page).getByLabel('Key').selectOption('claude_key')
  await expect(form(page).getByRole('alert')).toHaveCount(0)
  await expect(form(page).getByRole('button', { name: 'Try' })).toBeEnabled()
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
    provider: 'Claude',
    model: 'claude-opus-5-5',
    secret: 'claude_key',
    changedBy: 'e2e_admin',
  })
  expect(await read.text()).not.toContain(key)
  expect(sql(readEnvironment(), 'SELECT comment FROM agent_registry.settings_revision', app.database)).toBe(
    'For the pilot with the finance team',
  )

  // The secret says that the agent names it, and stays while it does.
  await page.getByRole('complementary', { name: 'Sections of Administration' }).getByRole('link', { name: 'Secrets' }).click()
  const row = secrets(page).locator('tbody tr', { hasText: 'claude_key' })
  await expect(row).toContainText("The agent, as its provider's key")
  await expect(row.getByRole('button', { name: 'Delete secret claude_key' })).toBeDisabled()
  await row.getByRole('link', { name: 'agent' }).click()
  await expect(page).toHaveURL(/\/administration\/agents$/)

  // What was changed and not saved is discarded, and the form says what is kept again.
  await form(page).getByLabel('Model').fill('claude-sonnet-5-5')
  await form(page).getByLabel('Offer the agent to the users').uncheck()
  await form(page).getByRole('button', { name: 'Discard changes' }).click()
  await expect(form(page).getByLabel('Model')).toHaveValue('claude-opus-5-5')
  await expect(form(page).getByLabel('Offer the agent to the users')).toBeChecked()

  // No longer offered, the agent keeps what it says of its provider.
  await form(page).getByLabel('Offer the agent to the users').uncheck()
  await form(page).getByRole('button', { name: 'Save' }).click()
  await expect(saving).toContainText('The agent is no longer offered to the users. What is said of its provider is kept.')
  await saving.getByRole('button', { name: 'Save' }).click()
  await expect(saving).toBeHidden()
  await expect(form(page).getByLabel('Offer the agent to the users')).not.toBeChecked()
  await expect(form(page).getByLabel('Key')).toHaveValue('claude_key')
  expect(await (await request.get('/api/administration/agent')).json()).toMatchObject({
    isEnabled: false,
    provider: 'Claude',
    model: 'claude-opus-5-5',
    secret: 'claude_key',
  })
})

test('trying asks for what the form says now, saved or not, and shows the answer or why there was none', async ({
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
  await form(page).getByLabel('Provider').selectOption('Claude')
  await form(page).getByLabel('Model').fill('claude-sonnet-5-5')
  await form(page).getByLabel('Key').selectOption('claude_key')
  await expect(form(page)).toContainText('The answer is a real one, which the account of the key is charged for')
  await form(page).getByRole('button', { name: 'Try' }).click()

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
  expect(await (await request.get('/api/administration/agent')).json()).toMatchObject({ provider: null, changedAt: null })

  // A provider that does not answer says why, and is asked again only when told to.
  await form(page).getByRole('button', { name: 'Try' }).click()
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

  await expect(form(page).getByLabel('Provider')).toBeVisible()
  await expect(form(page).getByLabel('Offer the agent to the users')).not.toBeChecked()
})
