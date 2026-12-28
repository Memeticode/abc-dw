import { expect, test } from '../support/app.ts'

// The schedules of refreshes, a tab of the Refresh page: one is created from a cron expression
// that the page says back in words while it is typed, in a time zone that is chosen, and is
// listed, opened to its next moments and what was done to it, changed, and removed. That a host
// starts the runs that are due is tested without a browser.

test('a schedule is created from a cron expression said in words, opened, changed, and removed', async ({ page, request }) => {
  test.slow()
  const registered = await request.post('/api/transformations', {
    data: { id: 'one', sql: 'SELECT 1 AS n', columns: [{ name: 'n', dataKind: 'Int32', isNullable: false }], mergeKeyColumns: ['n'] },
  })
  expect(registered.status()).toBe(201)

  // The feature opens on the graph, and its list has the graph first, then refreshing, then the transformations, then the metadata.
  await page.goto('/data-transformation')
  await expect(page).toHaveURL(/\/data-transformation\/graph$/)
  const list = page.getByRole('complementary', { name: 'Data transformation' })
  await expect(list.locator('.list-pane-heading')).toHaveText(['Graph', 'Refresh', 'Transformations', 'Metadata'])
  await expect(list.getByRole('link', { name: 'Graph', exact: true })).toHaveAttribute('aria-current', 'page')

  // Refreshing has two views: the schedules, which Refresh opens on, and the runs there were.
  await list.getByRole('link', { name: 'Refresh', exact: true }).click()
  const tabs = page.getByRole('navigation', { name: 'Views of refreshing' })
  await expect(page).toHaveURL(/\/data-transformation\/schedules$/)
  await expect(page).toHaveTitle(/^Refresh schedules/)
  await expect(tabs.getByRole('link', { name: 'Schedules' })).toHaveAttribute('aria-current', 'page')
  await tabs.getByRole('link', { name: 'Runs' }).click()
  await expect(page).toHaveURL(/\/data-transformation\/runs$/)
  await expect(page).toHaveTitle(/^Refresh runs/)
  await expect(tabs.getByRole('link', { name: 'Runs' })).toHaveAttribute('aria-current', 'page')

  // The feature in the menu leads to the graph again, and Refresh in the list to the schedules.
  await page.getByRole('link', { name: 'Data Transformation', exact: true }).click()
  await expect(page).toHaveURL(/\/data-transformation\/graph$/)
  await list.getByRole('link', { name: 'Refresh', exact: true }).click()
  await expect(page).toHaveURL(/\/data-transformation\/schedules$/)
  await expect(tabs.getByRole('link', { name: 'Schedules' })).toHaveAttribute('aria-current', 'page')
  await expect(page.getByRole('heading', { name: 'Nothing is scheduled yet' })).toBeVisible()

  // The form says an expression back in words, and what is none in what is wrong with it.
  await page.getByRole('button', { name: 'New schedule' }).click()
  const form = page.getByRole('dialog', { name: 'New schedule' })
  const create = form.getByRole('button', { name: 'Create schedule…' })
  await expect(create).toBeDisabled()
  await form.getByLabel('ID', { exact: true }).fill('every_morning')
  await form.getByLabel('Description').fill('Before work.')
  await expect(form.getByLabel('When it is due')).toHaveValue('0 6 * * *')
  await expect(form.locator('.schedule-says')).toContainText('Every day at 06:00')
  await form.getByLabel('When it is due').fill('0 6 * *')
  await expect(form.locator('.schedule-says')).toContainText('A cron expression has five fields')
  await expect(create).toBeDisabled()
  await form.getByRole('button', { name: 'Weekdays at 06:00' }).click()
  await expect(form.getByLabel('When it is due')).toHaveValue('0 6 * * MON-FRI')

  // The time zone is chosen by typing a part of its name, and the words and the next moments are in it.
  await form.getByLabel('Time zone').fill('oslo')
  await form.getByRole('option', { name: 'Europe/Oslo' }).click()
  await expect(form.getByLabel('Time zone')).toHaveValue('Europe/Oslo')
  await expect(form.locator('.schedule-says')).toContainText('Monday to Friday at 06:00 (Europe/Oslo)')
  await expect(form.locator('.schedule-says')).toContainText(/Next: .*6:00/)

  // It refreshes incrementally unless a reload is chosen.
  await expect(form.getByRole('radio', { name: /^Incremental/ })).toBeChecked()

  // Saving it says what that does and who owns it from then on, and takes why.
  await create.click()
  const creating = page.getByRole('dialog', { name: 'Create schedule every_morning' })
  await expect(creating).toContainText('Due Monday to Friday at 06:00 (Europe/Oslo), it refreshes every transformation, incrementally.')
  await expect(creating).toContainText('You become its owner')
  await creating.getByLabel('Why').fill('So the mornings have fresh figures')
  await creating.getByRole('button', { name: 'Create schedule' }).click()
  await expect(creating).toBeHidden()

  // It is listed with when it is due, in words and as it was written, and whose it is.
  const row = page.locator('table.schedules > tbody > tr', { hasText: 'every_morning' }).first()
  await expect(row).toContainText('Before work.')
  await expect(row).toContainText('Monday to Friday at 06:00 (Europe/Oslo)')
  await expect(row).toContainText('0 6 * * MON-FRI')
  await expect(row).toContainText('Every transformation')
  await expect(row).toContainText('Not due yet')
  await expect(row).toContainText('e2e_admin')
  await expect(row.getByText('On', { exact: true })).toBeVisible()

  // It opens to the next moments it is due at, at six in its own time, and to what was done to it.
  await row.getByRole('button', { name: 'More of schedule every_morning' }).click()
  const next = page.getByRole('region', { name: 'When schedule every_morning is next due' })
  await expect(next.locator('li')).toHaveCount(5)
  await expect(next.locator('li').first()).toContainText('6:00')
  await expect(next).toContainText('In the time of Europe/Oslo.')
  await expect(page.getByRole('region', { name: 'What came of the moments schedule every_morning was due' })).toContainText(
    'It has not been due since it was last saved.',
  )
  const history = page.getByRole('region', { name: 'What was done to schedule every_morning' })
  await expect(history).toContainText('Created')
  await expect(history).toContainText('Due Monday to Friday at 06:00 (Europe/Oslo).')
  await expect(history).toContainText('So the mornings have fresh figures')

  // Changed: it refreshes one transformation with what reads it, by a reload, an hour later, and is switched off.
  await row.getByRole('button', { name: 'Change schedule every_morning' }).click()
  const changing = page.getByRole('dialog', { name: 'Change schedule every_morning' })
  await expect(changing.getByLabel('ID', { exact: true })).toHaveCount(0)
  await expect(changing.getByLabel('Time zone')).toHaveValue('Europe/Oslo')
  await changing.getByLabel('The transformations chosen here').check()
  await expect(changing.getByRole('button', { name: 'Change schedule…' })).toBeDisabled()
  await changing.getByPlaceholder('Add a transformation').fill('on')
  await changing.getByRole('option', { name: 'one' }).click()
  await changing.getByLabel('After them, every transformation that reads them').check()
  await changing.getByLabel('When it is due').fill('0 7 * * MON-FRI')
  await expect(changing.locator('.schedule-says')).toContainText('Monday to Friday at 07:00 (Europe/Oslo)')
  await changing.getByLabel('Switched on').uncheck()
  await changing.getByRole('radio', { name: /^Reload/ }).check()
  await changing.getByRole('button', { name: 'Change schedule…' }).click()
  const confirming = page.getByRole('dialog', { name: 'Change schedule every_morning' })
  await expect(confirming).toContainText('it refreshes one, with what reads them, by a reload, once it is switched on.')
  await confirming.getByLabel('Why').fill('An hour later')
  await confirming.getByRole('button', { name: 'Change schedule', exact: true }).click()
  await expect(confirming).toBeHidden()
  await expect(row).toContainText('Monday to Friday at 07:00 (Europe/Oslo)')
  await expect(row).toContainText('one, with what reads them, by a reload')
  await expect(row.getByText('Off', { exact: true })).toBeVisible()
  await expect(next).toContainText('It is switched off, so it is never due.')
  await expect(history.locator('ol.timeline > li')).toHaveCount(2)
  const latest = history.locator('ol.timeline > li').first()
  await expect(latest).toContainText('Changed')
  await expect(latest).toContainText('Due Monday to Friday at 07:00 (Europe/Oslo), where it was Monday to Friday at 06:00 (Europe/Oslo).')
  await expect(latest).toContainText(
    'Refreshes: one, with what reads them, by a reload, where it was: Every transformation, incrementally.',
  )
  await expect(latest).toContainText('Switched off.')
  await expect(latest).toContainText('An hour later')

  // Removed, once what that does is said, it is gone.
  await row.getByRole('button', { name: 'Remove schedule every_morning' }).click()
  const removing = page.getByRole('dialog', { name: 'Remove schedule every_morning' })
  await expect(removing).toContainText('The runs it started stay.')
  await removing.getByRole('button', { name: 'Remove schedule' }).click()
  await expect(page.getByRole('heading', { name: 'Nothing is scheduled yet' })).toBeVisible()
  expect((await (await request.get('/api/refresh-schedules')).json()).schedules).toEqual([])
})
