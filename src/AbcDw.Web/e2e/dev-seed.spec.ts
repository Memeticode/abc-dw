import { execFile } from 'node:child_process'
import path from 'node:path'
import { pathToFileURL } from 'node:url'
import { expect, test } from './support/app.ts'
import { readEnvironment, repoRoot, sql, startHost } from './support/environment.ts'
import { addDomain, population, register } from './support/ontology.ts'

// The starter ontology of the development setup, in .dev/seed/ontology: that the application
// takes all of it as it is written, that running it again changes nothing, and that it says
// what to do when it cannot run. So a rule of the ontology that changes is noticed here, and
// not on the day someone sets a database up.

const folder = path.join(repoRoot, '.dev', 'seed', 'ontology')

// The seed registers its definitions one after another, which takes a while when other tests run beside it.
test.setTimeout(120_000)

/** A definition as the starter ontology writes it. */
interface Written {
  kind: string
  id: string
  name: string
  singularName?: string
}

/** What the starter ontology holds, read from the file the seed reads. */
async function starter(): Promise<{ domains: { id: string }[]; objects: Written[] }> {
  return await import(pathToFileURL(path.join(folder, 'starter-ontology.mjs')).href)
}

/** Runs the seed against a host, as it is run by hand, and answers with how it ended and what it wrote. */
function seed(url: string): Promise<{ code: number; output: string }> {
  return new Promise((resolve) => {
    execFile(process.execPath, [path.join(folder, 'seed.mjs'), url], (error, stdout, stderr) => {
      resolve({ code: error === null ? 0 : typeof error.code === 'number' ? error.code : 1, output: stdout + stderr })
    })
  })
}

test('the starter ontology registers whole, and running it again adds nothing', async ({ app, request, page }) => {
  const { domains, objects } = await starter()
  const all = domains.length + objects.length
  const ofKind = (kind: string) => objects.filter((each) => each.kind === kind).length

  const first = await seed(app.url)

  expect(first.output).toContain(`Added ${all} of ${all}.`)
  expect(first.code).toBe(0)
  const overview = await (await request.get('/api/ontology')).json()
  expect(overview).toMatchObject({
    populations: ofKind('Population'),
    relations: ofKind('Relation'),
    rules: ofKind('Rule'),
    domains: domains.length,
  })

  // Nothing of it is worth a second look, which only a population can be, and each says in its history why it is there.
  // Every population is called as the collection it is, and says what one of its members is called.
  for (const each of objects.filter((object) => object.kind === 'Population')) {
    const object = await (await request.get(`/api/ontology/objects/${each.id}`)).json()
    expect(object.notes, each.id).toEqual([])
    expect(object.definition.name, each.id).toBe(each.name)
    expect(object.definition.singularName, each.id).toBe(each.singularName)
    expect(each.singularName, each.id).not.toBe(each.name)
  }
  const history = await (await request.get('/api/ontology/objects/customer/revisions')).json()
  expect(history.revisions[0].comment).toBe('Starter ontology of the development setup')

  // A second run finds all of it there, and the ontology is as it was.
  const again = await seed(app.url)
  expect(again.output).toContain(`Nothing was added: ${all} were there already and were left as they are.`)
  expect(again.code).toBe(0)
  expect((await (await request.get('/api/ontology')).json()).changeNumber).toBe(overview.changeNumber)

  // It reads as it was written: documentation as a page, and the whole of it as a graph.
  await page.goto('/ontology/objects/sales-order')
  await expect(page.getByRole('heading', { level: 5, name: 'Where it stands' })).toBeVisible()
  await expect(page.locator('.markdown').getByRole('row')).toHaveCount(4)
  await expect(page.locator('.part').filter({ hasText: 'Subsets' }).getByRole('link')).toHaveText(['cancelled-order', 'open-order', 'shipped-order'])
  await page.goto('/ontology/graph')
  await expect(page.locator('.ontology-graph a.dependency-box.population')).toHaveCount(ofKind('Population'))
  await expect(page.locator('.ontology-graph a.dependency-box.relation')).toHaveCount(ofKind('Relation'))
})

test('what the ontology has already is left as it is, and what can no longer be registered says why', async ({ app, request }) => {
  const { domains, objects } = await starter()
  // A knowledge domain and a population of one's own under IDs the starter has too, and a population that was removed.
  await addDomain(request, 'sales', 'Sales', 'Sales-related information')
  await register(request, population('customer', 'Buyers', 'Buyer'), population('prospect', 'Leads', 'Lead'))
  expect((await request.delete('/api/ontology/objects/prospect')).status()).toBe(204)

  const run = await seed(app.url)

  // Everything else is registered. The one rule about what was removed is refused, in the words of the application.
  const others = domains.length + objects.length - 4
  expect(run.output).toContain(`Added ${others} of ${domains.length + objects.length}: 3 were there already and were left as they are.`)
  expect(run.output).toContain('1 was refused:')
  expect(run.output).toMatch(/rule prospect-has-not-ordered: .*prospect/)
  expect(run.code).toBe(1)

  const sales = await (await request.get('/api/ontology/domains/sales')).json()
  expect(sales.description).toBe('Sales-related information')
  const customer = await (await request.get('/api/ontology/objects/customer')).json()
  expect(customer.definition.name).toBe('Buyers')
  expect(customer.definition.subsetOf).toEqual([])
  expect(customer.revision).toBe(1)
  const prospect = await (await request.get('/api/ontology/objects/prospect')).json()
  expect(prospect.removedAt).not.toBeNull()
  expect(prospect.definition.name).toBe('Leads')
})

test('the seed says what to do when the database is not set up, and when no host answers', async () => {
  // A database that nothing was set up in, and a host over it.
  const environment = readEnvironment()
  const database = `bare_${process.pid}_${Date.now().toString(36)}`
  sql(environment, `CREATE DATABASE "${database}"`)
  const host = await startHost(environment, database)
  try {
    const run = await seed(host.url)

    expect(run.output).toContain(`Open ${host.url}/administration and set the database up, then run this again.`)
    expect(run.code).toBe(1)
  } finally {
    await host.stop()
  }

  // The host has gone, and nothing answers where it was.
  const nobody = await seed(host.url)
  expect(nobody.output).toContain(`No host answers at ${host.url}.`)
  expect(nobody.output).toContain('dotnet run --project src/AbcDw.Host')
  expect(nobody.code).toBe(1)
})
