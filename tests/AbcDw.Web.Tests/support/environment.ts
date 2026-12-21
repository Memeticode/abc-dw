import { execFileSync, spawn } from 'node:child_process'
import { readFileSync, writeFileSync } from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

// What the browser tests run against: a PostgreSQL container that lasts as long as the run,
// and a host for each database, started from the build the run made.

const here = path.dirname(fileURLToPath(import.meta.url))

/** The folder of the browser tests. */
const testsRoot = path.resolve(here, '..')

/** The folder of the repository. */
export const repoRoot = path.resolve(testsRoot, '..', '..')

/** The folder of the web project, whose front end a run builds. */
export const webRoot = path.join(repoRoot, 'src', 'AbcDw.Web')

/**
 * Where a run keeps what it builds: the host, the front end, and what it knows of its
 * container. A host is started here, so the wwwroot folder here is the one it serves.
 */
export const runDir = path.join(testsRoot, '.run')

/** The host as the run built it. */
export const hostDir = path.join(runDir, 'host')

/** The front end as the run built it. */
export const wwwrootDir = path.join(runDir, 'wwwroot')

const stateFile = path.join(runDir, 'environment.json')

/** The label every container of the tests has, by which one that was left behind is found. */
export const containerLabel = 'abcdw.e2e'

/**
 * The database every test's database is a copy of: one that is set up, has an administrator
 * who is signed in, and holds nothing else.
 */
export const templateDatabase = 'abcdw_template'

/** The administrator every test's database has, whom a test is signed in as unless it says otherwise. */
export const administrator = { name: 'e2e_admin', password: 'only for the browser tests' }

/** The name of the cookie that holds a session's token. */
export const sessionCookie = 'abcdw_session'

/** The header a request to the API carries that is not a GET, as the front end sends it. */
export const requestHeader = { 'X-AbcDw-Request': '1' }

/** The container of a run: how it is called, and how its PostgreSQL is reached from this machine. */
export interface Environment {
  container: string
  port: number
  password: string
  /**
   * The token of the session the administrator has in the template, and so in every copy of
   * it. Empty until the template is made.
   */
  session: string
}

export function writeEnvironment(environment: Environment) {
  writeFileSync(stateFile, JSON.stringify(environment))
}

export function readEnvironment(): Environment {
  return JSON.parse(readFileSync(stateFile, 'utf8')) as Environment
}

/** Runs a program and answers with what it wrote. What it wrote as errors is part of the failure when it fails. */
export function run(program: string, args: string[], cwd?: string): string {
  return execFileSync(program, args, {
    cwd,
    encoding: 'utf8',
    stdio: ['ignore', 'pipe', 'pipe'],
    maxBuffer: 64 * 1024 * 1024,
  })
}

export const docker = (...args: string[]) => run('docker', args).trim()

/** Runs one statement in a database of the container, as its superuser. */
export function sql(environment: Environment, statement: string, database = 'postgres') {
  return docker('exec', environment.container, 'psql', '-U', 'postgres', '-d', database, '-v', 'ON_ERROR_STOP=1', '-qAt', '-c', statement)
}

/** A host that is running over one database. */
export interface Host {
  /** Where it answers, such as http://127.0.0.1:50123. */
  url: string
  /** What it has written to its log so far. */
  log: () => string
  /** Stops it, and answers once it has gone. */
  stop: () => Promise<void>
}

/**
 * The setup code a host wrote to its log, by which the first administrator of a deployment
 * is made. It writes it when someone asks who is signed in and the deployment has nobody to
 * sign in as, so that is asked first.
 */
export async function setupCodeOf(host: Host): Promise<string> {
  await fetch(`${host.url}/api/session`)
  for (let attempt = 0; attempt < 50; attempt++) {
    const written = /setup code to make one: (\S+)/.exec(host.log())
    if (written) return written[1]
    await new Promise((resolve) => setTimeout(resolve, 100))
  }

  throw new Error(`The host wrote no setup code to its log.\n${host.log()}`)
}

/**
 * The key the hosts of the tests encrypt the secrets they keep with: 32 bytes as base64. It
 * guards nothing but what the tests themselves make up.
 */
export const secretKey = 'AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA='

/**
 * Starts the host over a database of the container, on a port of its own that the machine
 * picks, and answers once it listens. It serves the front end the run built.
 *
 * @param settings Variables of the host's environment to set otherwise than a test's host
 * has them, such as an empty key for a host that is to keep no secret.
 */
export function startHost(
  environment: Environment,
  database: string,
  settings: Record<string, string> = {},
): Promise<Host> {
  const child = spawn('dotnet', [path.join(hostDir, 'AbcDw.Host.dll')], {
    cwd: runDir,
    env: {
      ...process.env,
      AbcDw__Engine: 'Postgres',
      ConnectionStrings__AbcDw:
        `Host=127.0.0.1;Port=${environment.port};Database=${database};Username=postgres;Password=${environment.password}`,
      AbcDw__Secrets__Key: secretKey,
      ASPNETCORE_URLS: 'http://127.0.0.1:0',
      ASPNETCORE_ENVIRONMENT: 'Production',
      DOTNET_ENVIRONMENT: 'Production',
      ...settings,
    },
    stdio: ['ignore', 'pipe', 'pipe'],
  })

  const stop = () =>
    new Promise<void>((resolve) => {
      if (child.exitCode !== null || child.signalCode !== null) {
        resolve()
        return
      }

      child.once('exit', () => resolve())
      child.kill()
    })

  return new Promise<Host>((resolve, reject) => {
    let written = ''
    let settled = false
    const fail = (reason: string) => {
      if (settled) return
      settled = true
      clearTimeout(timer)
      void stop().then(() => reject(new Error(`${reason}\n${written}`)))
    }
    const timer = setTimeout(() => fail('The host did not start listening within 60 seconds.'), 60_000)

    const read = (chunk: Buffer) => {
      written += chunk.toString()
      const listening = /Now listening on: (http:\/\/\S+)/.exec(written)
      if (listening && !settled) {
        settled = true
        clearTimeout(timer)
        resolve({ url: listening[1], log: () => written, stop })
      }
    }
    child.stdout.on('data', read)
    child.stderr.on('data', read)
    child.once('error', (error) => fail(`The host could not be started: ${error.message}`))
    child.once('exit', (code) => fail(`The host stopped as it started, with exit code ${code}.`))
  })
}
