// Registers the starter ontology of the development setup, which starter-ontology.mjs holds,
// through the API of a host that is running. Run it from the repository root, once the
// database is set up on the Administration page:
//
//   node .dev/seed/ontology/seed.mjs                          the host of the development setup
//   node .dev/seed/ontology/seed.mjs http://localhost:5081    a host somewhere else
//
// It adds what is missing and changes nothing that is there. A knowledge domain or an object
// that the ontology has already is left as it is, also one that was changed or removed since,
// so it can be run again at any time, and what you made of the ontology is yours.
//
// An ontology is changed through the application and nowhere else, which keeps the record of
// every revision. That is why this is not SQL that the compose file runs, as the other seeds are.

import { domains, objects } from './starter-ontology.mjs'

const host = (process.argv[2] ?? 'http://localhost:5080').replace(/\/+$/, '')
const api = `${host}/api/ontology`

/** Why each of them is registered, which is kept in its history. */
const comment = 'Starter ontology of the development setup'

/** Stops with what went wrong, in words that say what to do about it. */
function stop(message) {
  console.error(message)
  process.exit(1)
}

/** Asks the API, and answers with the status and what it said. A host that does not answer ends the run. */
async function ask(method, path, body) {
  let response
  try {
    response = await fetch(`${api}${path}`, {
      method,
      headers: body === undefined ? undefined : { 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body),
    })
  } catch {
    stop(
      `No host answers at ${host}.\n` +
        'Start it from the repository root with: dotnet run --project src/AbcDw.Host\n' +
        'Then run this again. A host somewhere else is named after the script.',
    )
  }

  const said = await response.text()
  let answer = null
  try {
    answer = said === '' ? null : JSON.parse(said)
  } catch {
    // What is not JSON is no answer of the API, and is told as it came.
  }
  return { status: response.status, answer, said }
}

/** Why the API refused, in its own words. */
const reasonOf = ({ status, answer, said }) => answer?.detail ?? answer?.title ?? (said === '' ? `It answered ${status}.` : said)

const kindWord = (kind) => kind.toLowerCase()

// The ontology has to be there to be added to.
const overview = await ask('GET', '')
if (overview.status !== 200) {
  stop(
    overview.answer?.code === 'database-not-set-up'
      ? `${reasonOf(overview)}\nOpen ${host}/administration and set the database up, then run this again.`
      : `The host at ${host} does not answer for the ontology: ${reasonOf(overview)}`,
  )
}

// What the ontology has already, read once: the knowledge domains, and every object that is or was.
const domainsThere = await ask('GET', '/domains')
const objectsThere = await ask('GET', '/objects?removed=true')
if (domainsThere.status !== 200 || objectsThere.status !== 200) {
  stop(`The host at ${host} does not say what its ontology holds: ${reasonOf(domainsThere.status !== 200 ? domainsThere : objectsThere)}`)
}
const domainIds = new Set(domainsThere.answer.map((each) => each.id))
const objectsById = new Map(objectsThere.answer.items.map((each) => [each.id, each]))

console.log(`The starter ontology, for the host at ${host}`)
let added = 0
let there = 0
const refused = []

console.log('\nKnowledge domains')
for (const domain of domains) {
  if (domainIds.has(domain.id)) {
    there++
    console.log(`  there already  ${domain.id}`)
    continue
  }

  const answer = await ask('POST', '/domains', domain)
  if (answer.status === 201) {
    added++
    console.log(`  added          ${domain.id}`)
  } else {
    refused.push(`knowledge domain ${domain.id}: ${reasonOf(answer)}`)
    console.log(`  refused        ${domain.id}`)
  }
}

console.log('\nPopulations, relations, and rules')
for (const object of objects) {
  // An ID is an object's own for good, so one that was removed is there as well, and stays removed.
  const existing = objectsById.get(object.id)
  if (existing !== undefined) {
    there++
    console.log(`  ${existing.removedAt ? 'removed since ' : 'there already '} ${kindWord(object.kind).padEnd(10)}  ${object.id}`)
    continue
  }

  const answer = await ask('POST', '/objects', { ...object, comment })
  if (answer.status === 201) {
    added++
    console.log(`  registered      ${kindWord(object.kind).padEnd(10)}  ${object.id}`)
  } else {
    refused.push(`${kindWord(object.kind)} ${object.id}: ${reasonOf(answer)}`)
    console.log(`  refused         ${kindWord(object.kind).padEnd(10)}  ${object.id}`)
  }
}

console.log(
  '\n' +
    (added === 0 ? 'Nothing was added' : `Added ${added} of ${domains.length + objects.length}`) +
    (there === 0 ? '.' : `: ${there} ${there === 1 ? 'was' : 'were'} there already and ${there === 1 ? 'was' : 'were'} left as ${there === 1 ? 'it is' : 'they are'}.`),
)

if (refused.length > 0) {
  // What names something that was changed or removed since is refused, and says why.
  console.error(`\n${refused.length} ${refused.length === 1 ? 'was' : 'were'} refused:`)
  for (const each of refused) console.error(`  ${each}`)
  process.exit(1)
}

console.log(`Open ${host}/ontology to look at it.`)
