import { readFileSync } from 'node:fs'
import path from 'node:path'
import { expect, type APIRequestContext } from '@playwright/test'
import { readEnvironment, repoRoot, sql } from '../support/environment.ts'

// What the tests of reports are written over: the call report the core's tests keep, and the
// ten calls it is asked of, in the database and in the semantic layer.

/** The call report the core's tests keep: a count of all calls, and the calls by country, by state, and one by one. */
export const callPerformance = (): Record<string, any> =>
  JSON.parse(
    readFileSync(
      path.join(repoRoot, 'tests', 'AbcDw.Core.Tests', 'Reporting', 'Fixtures', 'call-performance.report.json'),
      'utf8',
    ),
  )

/** The same report in version 2 of the format, with a period that narrows both of its queries by the day a call was placed on. */
export const datedCallPerformance = (): Record<string, any> =>
  JSON.parse(
    readFileSync(
      path.join(repoRoot, 'tests', 'AbcDw.Core.Tests', 'Reporting', 'Fixtures', 'call-performance.v2.report.json'),
      'utf8',
    ),
  )

/** Ten calls to the people of three states of two countries, four of them hot. The call of ID n was placed on the n-th of March 2026. */
const calls = `
  CREATE TABLE reference.person (id int NOT NULL PRIMARY KEY, name varchar(40), country varchar(10), state varchar(10));
  CREATE TABLE reference.call (id bigint NOT NULL PRIMARY KEY, status varchar(20), duration decimal(9, 2), placed_on date, person_id int);
  GRANT SELECT ON reference.person, reference.call TO abcdw_consumer;
  INSERT INTO reference.person VALUES (1, 'Person of MA', 'US', 'MA'), (2, 'Person of NH', 'US', 'NH'), (3, 'Person of ON', 'CA', 'ON');
  INSERT INTO reference.call VALUES
    (1, 'hot', 10, DATE '2026-03-01', 1), (2, 'cold', 20, DATE '2026-03-02', 1), (3, 'cold', 30, DATE '2026-03-03', 1),
    (4, 'hot', 40, DATE '2026-03-04', 2), (5, 'hot', 50, DATE '2026-03-05', 2),
    (6, 'hot', 60, DATE '2026-03-06', 3), (7, 'cold', 70, DATE '2026-03-07', 3), (8, 'cold', 80, DATE '2026-03-08', 3),
    (9, 'cold', 90, DATE '2026-03-09', 3), (10, 'cold', 100, DATE '2026-03-10', 3);
`

export async function put(request: APIRequestContext, address: string, data: unknown) {
  const answer = await request.put(address, { data })
  expect(answer.status(), await answer.text()).toBe(200)
  return answer.json()
}

/** The calls, with what is said of all of them: how they are cut, and how many there are, under the ID given. */
export const call = (count: string) => ({
  singularId: 'call',
  pluralId: 'calls',
  singularName: 'Call',
  pluralName: 'All Calls',
  entityAttributeFields: [
    { id: 'id', kind: 'integer' },
    { id: 'status', kind: 'text' },
    { id: 'duration', kind: 'number' },
    { id: 'placed-on', kind: 'date' },
  ],
  entityRelationFields: [{ id: 'person', target: 'person' }],
  keyFields: ['id'],
  populationSegmentFields: [
    { id: 'country', kind: 'text', expression: 'person.country' },
    { id: 'state', kind: 'text', expression: 'person.state' },
  ],
  populationAttributeFields: [{ id: count, kind: 'integer', expression: 'members().count()' }],
})

/** Puts the calls in the database, defines them in the semantic layer as the populations `calls` and `people`, and maps them to their tables. */
export async function seed(request: APIRequestContext, database: string) {
  sql(readEnvironment(), calls, database)
  await put(request, '/api/semantic/populations/people', {
    definition: {
      singularId: 'person',
      pluralId: 'people',
      singularName: 'Person',
      entityAttributeFields: [
        { id: 'id', kind: 'integer' },
        { id: 'name', kind: 'text' },
        { id: 'country', kind: 'text' },
        { id: 'state', kind: 'text' },
      ],
      keyFields: ['id'],
    },
  })
  await put(request, '/api/semantic/populations/calls', { definition: call('total-calls') })
  // A population is mapped under its plural ID, to the table that is named as one of its entities is.
  const mapped = (population: string, table: string, fields: [string, string][]) => ({
    definition: {
      population,
      core: {
        dataset: { schema: 'reference', name: table },
        fields: fields.map(([field, column]) => ({ field, column: { name: column } })),
      },
    },
  })
  await put(
    request,
    '/api/semantic/populations/people/mapping',
    mapped('people', 'person', [
      ['id', 'id'],
      ['name', 'name'],
      ['country', 'country'],
      ['state', 'state'],
    ]),
  )
  await put(
    request,
    '/api/semantic/populations/calls/mapping',
    mapped('calls', 'call', [
      ['id', 'id'],
      ['status', 'status'],
      ['duration', 'duration'],
      ['placed-on', 'placed_on'],
      ['person', 'person_id'],
    ]),
  )
}
