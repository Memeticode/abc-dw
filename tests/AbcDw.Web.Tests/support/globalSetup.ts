import { execFileSync } from 'node:child_process'
import { mkdirSync, readFileSync } from 'node:fs'
import path from 'node:path'
import {
  administrator,
  containerLabel,
  docker,
  hostDir,
  repoRoot,
  requestHeader,
  run,
  runDir,
  sessionCookie,
  setupCodeOf,
  sql,
  startHost,
  templateDatabase,
  webRoot,
  writeEnvironment,
  wwwrootDir,
  type Environment,
} from './environment.ts'

/** How long a container of an earlier run may be around before it counts as left behind. */
const leftBehindAfterMs = 3 * 60 * 60 * 1000

/**
 * Makes what every test needs, once for a run: the host and the front end as they are in the
 * working tree, a PostgreSQL container, and in it a database that is set up, has an
 * administrator who is signed in, and holds nothing else, which each test gets a copy of.
 */
/** The image of the server the tests' databases are on, built from .dev/postgres. */
const postgresImage = 'abcdw-e2e-postgres:17'

export default async function globalSetup() {
  mkdirSync(runDir, { recursive: true })

  if (!process.env.ABCDW_E2E_SKIP_BUILD) {
    // Built apart from the folders a host of one's own runs from and serves, so that neither is in the way of the other.
    run('dotnet', ['build', path.join(repoRoot, 'src', 'AbcDw.Host'), '-o', hostDir, '--nologo', '-v', 'quiet'])
    run(
      process.execPath,
      [path.join(webRoot, 'node_modules', 'vite', 'bin', 'vite.js'), 'build', '--outDir', wwwrootDir, '--emptyOutDir', '--logLevel', 'warn'],
      webRoot,
    )
  }

  removeContainersLeftBehind()

  // The PostgreSQL the development database runs on, which has what reading a SQL Server needs.
  // It is built the first time, which takes the network once, and is kept by Docker from then on.
  docker('build', '-q', '-t', postgresImage, path.join(repoRoot, '.dev', 'postgres'))
  makeRoomForConnections(postgresImage)

  const password = 'e2e_only'
  const container = `abcdw-e2e-${process.pid}`
  startContainer(container, password)

  // What it is mapped to on this machine, such as 127.0.0.1:50432.
  const port = Number(docker('port', container, '5432/tcp').split('\n')[0].split(':').pop())
  const environment: Environment = { container, port, password, session: '' }
  writeEnvironment(environment)
  await untilItAnswers(environment)

  // Set up through the host, as a deployment is: its first administrator is made with the setup
  // code from the host's log, which sets the database up and signs them in. The session is in
  // the database, so every copy of the database has it, and a test is signed in from the start.
  sql(environment, `CREATE DATABASE "${templateDatabase}"`)
  const host = await startHost(environment, templateDatabase)
  try {
    const answer = await fetch(`${host.url}/api/setup`, {
      method: 'POST',
      headers: { ...requestHeader, 'Content-Type': 'application/json' },
      body: JSON.stringify({ code: await setupCodeOf(host), ...administrator }),
    })
    if (!answer.ok) {
      throw new Error(`Setting the deployment up was answered ${answer.status}: ${await answer.text()}`)
    }

    const session = answer.headers.getSetCookie().find((cookie) => cookie.startsWith(`${sessionCookie}=`))
    if (!session) {
      throw new Error('Setting the deployment up gave no session.')
    }

    writeEnvironment({ ...environment, session: session.split(';')[0].slice(sessionCookie.length + 1) })
  } finally {
    // Its connections go with it, and a database can only be copied while nobody is connected to it.
    await host.stop()
  }
}

/**
 * On Windows, has the memory of the machine Docker runs in looked at, and its caches freed when
 * too little of what is free is in pieces a new connection into a container can use. What is
 * looked at and done, and why, is in tests/free-docker-memory.sh, which the .NET tests run as
 * well: it is run as root in a container of the image, with the kernel's settings open to it,
 * and says what it found and did in one line. Whatever goes wrong with it, the run goes on.
 */
function makeRoomForConnections(image: string) {
  if (process.platform !== 'win32') return

  try {
    // The shell takes the script as it is written for it, whatever line ends Git gave the file here.
    const script = readFileSync(path.join(repoRoot, 'tests', 'free-docker-memory.sh'), 'utf8').replace(/\r\n/g, '\n')
    const said = execFileSync(
      'docker',
      ['run', '--rm', '--pull', 'never', '--user', '0', '--security-opt', 'systempaths=unconfined', '--entrypoint', 'sh', image, '-c', script],
      { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'], timeout: 3 * 60 * 1000 },
    )
    console.log(said.trim())
  } catch (error) {
    // The first line of what Docker said of it, or where it said nothing, that it did not end in time or did not start.
    const refused = (error as { stderr?: string }).stderr?.trim() || (error as Error).message
    console.log(`The memory of Docker's machine was left as it is: ${refused.split(/\r?\n/)[0]}`)
  }
}

/**
 * Starts the container, on a port of this machine that Docker picks. The machine keeps some
 * ports to itself, and a container that was given one of those does not start, so it is
 * tried a few times.
 */
function startContainer(container: string, password: string) {
  for (let attempt = 1; ; attempt++) {
    try {
      docker(
        'run', '-d', '--rm',
        '--name', container,
        '--label', containerLabel,
        '-e', `POSTGRES_PASSWORD=${password}`,
        '-p', '127.0.0.1::5432',
        postgresImage,
      )
      return
    } catch (error) {
      try {
        docker('rm', '-f', container)
      } catch {
        // There was nothing to remove.
      }

      if (attempt === 3) throw error
    }
  }
}

/**
 * PostgreSQL in a new container starts, sets itself up, stops, and starts again, so that it
 * answers once does not mean it stays. It is asked until it has answered several times in a row.
 */
async function untilItAnswers(environment: Environment) {
  let inARow = 0
  for (let attempt = 0; attempt < 240 && inARow < 3; attempt++) {
    try {
      sql(environment, 'SELECT 1')
      inARow++
    } catch {
      inARow = 0
    }

    await new Promise((resolve) => setTimeout(resolve, 250))
  }

  if (inARow < 3) {
    throw new Error('PostgreSQL in the container did not answer within a minute.')
  }
}

/** Removes the containers of runs that were cut short, which are those that have been around for hours. */
function removeContainersLeftBehind() {
  for (const id of docker('ps', '-aq', '--filter', `label=${containerLabel}`).split('\n').filter(Boolean)) {
    const created = Date.parse(docker('inspect', '--format', '{{.Created}}', id))
    if (Number.isFinite(created) && Date.now() - created > leftBehindAfterMs) {
      docker('rm', '-f', id)
    }
  }
}
