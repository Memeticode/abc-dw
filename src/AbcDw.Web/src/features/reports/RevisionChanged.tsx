import { useQueryClient } from '@tanstack/react-query'
import { reportKeys } from '../../api/reports'

/**
 * Says that a kept report was saved again since it was opened here, and offers to read it
 * as it is now. Reading it again opens the report anew, and its rows are read from the top:
 * nothing that was read from the revision before is shown under what the new one says.
 */
export function RevisionChanged({ report, latest, says }: { report: string; latest: number; says: string }) {
  const queryClient = useQueryClient()

  return (
    <div className="note warning" role="alert">
      <p>{says}</p>
      <button
        type="button"
        className="button small"
        onClick={() => {
          void queryClient.invalidateQueries({ queryKey: reportKeys.list })
          void queryClient.invalidateQueries({ queryKey: reportKeys.one(report) })
        }}
      >
        Read revision {latest}
      </button>
    </div>
  )
}
