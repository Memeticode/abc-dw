import { expect, test } from '../support/app.ts'

// Laying SQL out: a key in the box SQL is written in, and a button under it, put each clause on
// lines of its own with its keywords in capitals. What the SQL says stays as it is.

test('the SQL of a transformation is laid out over lines by a key in its box and by the button under it', async ({ page }) => {
  await page.goto('/data-transformation/new')
  const box = page.getByRole('textbox', { name: 'SQL' })
  const lines = page.locator('.sql-editor .cm-line')
  const format = page.getByRole('button', { name: 'Format', exact: true })
  await expect(format).toBeDisabled()

  await box.fill('select order_id, sum(amount) as amount from source_erp.orders where amount > 0 group by order_id')
  await expect(lines).toHaveCount(1)
  await box.press('Shift+Alt+F')
  const laidOut = [
    'SELECT',
    'order_id,',
    'sum(amount) AS amount',
    'FROM',
    'source_erp.orders',
    'WHERE',
    'amount > 0',
    'GROUP BY',
    'order_id',
  ]
  await expect(lines).toHaveText(laidOut)
  await expect(lines.nth(1)).toHaveText(/^ {2}order_id,$/, { useInnerText: true })

  // It is one change, which is taken back like any other, and the button does the same as the key.
  await box.press('Control+z')
  await expect(lines).toHaveCount(1)
  await format.click()
  await expect(lines).toHaveText(laidOut)

  // SQL that cannot be laid out is left as it is, and the form says so until the SQL is another.
  await box.fill('select order_id from (')
  await format.click()
  const why = page.getByRole('status').filter({ hasText: 'This SQL could not be laid out' })
  await expect(why).toBeVisible()
  await expect(lines.first()).toHaveText('select order_id from (')
  await box.fill('select 1 as one')
  await expect(why).toHaveCount(0)
})
