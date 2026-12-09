import { useEffect } from 'react'
import { useLocation } from 'react-router'
import { titleOf } from './pageTitle'

/**
 * Keeps what the browser's tab says in step with the address, so a tab, an entry of the
 * browser's history, and a bookmark each say what they open. It shows nothing itself.
 */
export function DocumentTitle() {
  const { pathname, search } = useLocation()

  useEffect(() => {
    document.title = titleOf(pathname, search)
  }, [pathname, search])

  return null
}
