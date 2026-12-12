import { docker, readEnvironment } from './environment.ts'

/** Removes the container of the run, with every database the tests made in it. */
export default function globalTeardown() {
  try {
    docker('rm', '-f', readEnvironment().container)
  } catch {
    // It is gone already, or was never made. A container that stays is removed by a later run.
  }
}
