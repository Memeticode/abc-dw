import { useQueryClient } from '@tanstack/react-query'
import { useCallback, useSyncExternalStore } from 'react'
import { reportKeys, revisionChangeOf } from '../../api/reports'

/**
 * The revision a kept report is at, once any page that was asked for one source was refused
 * because the report was saved again since. Null until then. Every element of a report reads
 * its own pages, so the view that holds them learns it here: what the others still show was
 * read from a revision the report is no longer at.
 */
export function useChangedRevision(sourceKey: string): number | null {
  const cache = useQueryClient().getQueryCache()
  return useSyncExternalStore(
    useCallback((notify: () => void) => cache.subscribe(notify), [cache]),
    () => {
      for (const query of cache.findAll({ queryKey: reportKeys.pages(sourceKey) })) {
        const changed = revisionChangeOf(query.state.error)
        if (changed !== null) return changed.latest
      }

      return null
    },
  )
}
