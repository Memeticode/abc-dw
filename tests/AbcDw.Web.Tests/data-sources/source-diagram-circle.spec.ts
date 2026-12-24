import { expect, test } from '../support/app.ts'
import { readEnvironment, sql } from '../support/environment.ts'

// The diagram of a source whose tables refer to one another in a circle: the circle is cut, and
// each table still has a place of its own.

test('tables that refer to each other in a circle are each given a place in the diagram', async ({ app, page, request }) => {
  sql(
    readEnvironment(),
    `CREATE SCHEMA ring;
     CREATE TABLE ring.a (a_id integer PRIMARY KEY, b_id integer);
     CREATE TABLE ring.b (b_id integer PRIMARY KEY, a_id integer REFERENCES ring.a);
     ALTER TABLE ring.a ADD FOREIGN KEY (b_id) REFERENCES ring.b;`,
    app.database,
  )
  expect((await request.post('/api/data-sources', { data: { id: 'ring' } })).status()).toBe(201)
  for (const [id, columns] of [
    ['a', ['a_id', 'b_id']],
    ['b', ['b_id', 'a_id']],
  ] as const) {
    const answer = await request.post('/api/data-sources/ring/datasets', {
      data: { id, backingRelation: { schema: 'ring', name: id }, columns },
    })
    expect(answer.status(), await answer.text()).toBe(201)
  }

  await page.goto('/data-sources/sources/ring?tab=diagram')
  const drawing = page.getByRole('group', { name: 'The datasets of ring and the foreign keys between them' })
  await expect(drawing.locator('.er-title')).toHaveText(['a', 'b'])
  await expect(drawing.locator('.er-line')).toHaveCount(2)

  // Side by side, inside the drawing, and not on one another.
  const width = Number(await drawing.getAttribute('width'))
  const places = await drawing
    .locator('.er-frame')
    .evaluateAll((frames) => frames.map((frame) => ({ x: Number(frame.getAttribute('x')), width: Number(frame.getAttribute('width')) })))
  expect(Number.isFinite(width)).toBe(true)
  for (const place of places) {
    expect(place.x).toBeGreaterThanOrEqual(0)
    expect(place.x + place.width).toBeLessThanOrEqual(width)
  }
  const [left, right] = [...places].sort((a, b) => a.x - b.x)
  expect(left.x + left.width).toBeLessThan(right.x)
})
