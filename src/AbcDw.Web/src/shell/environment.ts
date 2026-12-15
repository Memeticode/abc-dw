import { useQuery } from '@tanstack/react-query'
import { administrationKeys, getEnvironment, type EnvironmentSettings } from '../api/administration'

// What the deployment calls itself, as the shell reads it and says it: on the button at the
// top of the navigation, and at the end of the title of the browser's tab.

/** What the application is called, which is what a deployment goes by until it is given a name of its own. */
export const applicationName = 'AbcDw'

/** A deployment that has been given nothing: it goes by the name of the application, with no tag and no colour. */
const unnamed: EnvironmentSettings = { name: null, tag: null, color: null, showsTag: true }

/**
 * What this deployment calls itself, as the Administration page set it. Until the answer is
 * there, and when there is none to have because the database is not set up or cannot be
 * reached, it is a deployment that has been given nothing: the shell is never without a name.
 */
export function useEnvironment(): EnvironmentSettings {
  const environment = useQuery({
    queryKey: administrationKeys.environment,
    queryFn: getEnvironment,
    // It changes rarely, and is asked for by every page.
    staleTime: 60_000,
  })
  return environment.data ?? unnamed
}

/** The name a deployment goes by: its own, or the application's. */
export const nameOf = (environment: EnvironmentSettings) => environment.name ?? applicationName

/** The tag a deployment shows, or null when it has none or keeps it to itself. */
export const shownTagOf = (environment: EnvironmentSettings) => (environment.showsTag ? environment.tag : null)

/**
 * The classes that mark something with a deployment's colour, or nothing for a deployment
 * that has none. The shade itself is in the styles, where it can be one that reads well on
 * what it is shown on.
 */
export const colorClassOf = (environment: EnvironmentSettings) =>
  environment.color === null ? '' : ` marked env-${environment.color.toLowerCase()}`
