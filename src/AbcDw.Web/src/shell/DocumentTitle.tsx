import { useEffect } from 'react'
import { useLocation } from 'react-router'
import { nameOf, shownTagOf, useEnvironment } from './environment'
import { titleOf } from './pageTitle'

/**
 * Keeps what the browser's tab says in step with the address and with what the deployment
 * is called, so a tab, an entry of the browser's history, and a bookmark each say what they
 * open and where. It shows nothing itself.
 */
export function DocumentTitle() {
  const { pathname, search } = useLocation()
  const environment = useEnvironment()
  const tag = shownTagOf(environment)
  const application = tag === null ? nameOf(environment) : `${nameOf(environment)} (${tag})`

  useEffect(() => {
    document.title = titleOf(pathname, search, application)
  }, [pathname, search, application])

  return null
}
