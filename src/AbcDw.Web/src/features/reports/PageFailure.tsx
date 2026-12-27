import { useQueryClient } from '@tanstack/react-query'
import { ApiError, errorText } from '../../api/client'
import { isStalePath, reportKeys } from '../../api/reports'

/** What stands between a query and the data, as the API lists it when a page cannot be read from the data. */
function diagnosticsOf(error: unknown): string[] {
  const diagnostics = error instanceof ApiError ? error.problem?.diagnostics : undefined
  return Array.isArray(diagnostics)
    ? diagnostics.flatMap((each) => (typeof each?.message === 'string' ? [each.message as string] : []))
    : []
}

/**
 * Says why the rows of one element could not be read, in the place of those rows, so that
 * the rest of the report stays as it is. A page that was asked under a row that is no longer
 * there, or under rows read before something changed, is put right by reading the report
 * again from the top. Anything else can be tried again where it is.
 */
export function PageFailure({ error, sourceKey, onRetry }: { error: unknown; sourceKey: string; onRetry: () => void }) {
  const queryClient = useQueryClient()
  const diagnostics = diagnosticsOf(error)

  return isStalePath(error) ? (
    <div className="note warning" role="alert">
      <p>These rows were opened under a row that is no longer there, or the report has changed since that row was read.</p>
      <button
        type="button"
        className="button small"
        onClick={() => void queryClient.invalidateQueries({ queryKey: reportKeys.pages(sourceKey) })}
      >
        Read the report again
      </button>
    </div>
  ) : (
    <div className="note error" role="alert">
      <p>{errorText(error)}</p>
      {diagnostics.length > 0 && (
        <ul>
          {diagnostics.map((message, index) => (
            <li key={index}>{message}</li>
          ))}
        </ul>
      )}
      <button type="button" className="button small" onClick={onRetry}>
        Try again
      </button>
    </div>
  )
}
