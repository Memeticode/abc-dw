import { useQueryClient } from '@tanstack/react-query'
import { ApiError, errorText } from '../../api/client'
import { isStalePath, reportKeys, revisionChangeOf } from '../../api/reports'
import { RevisionChanged } from './RevisionChanged'

/**
 * What the API lists when a page cannot be read: what stands between a query and the data,
 * and what is wrong with the report or with what was set of its parameters.
 */
function diagnosticsOf(error: unknown): string[] {
  const problem = error instanceof ApiError ? error.problem : null
  return [problem?.diagnostics, problem?.errors].flatMap((listed) =>
    Array.isArray(listed) ? listed.flatMap((each) => (typeof each?.message === 'string' ? [each.message as string] : [])) : [],
  )
}

/**
 * Says why the rows of one element could not be read, in the place of those rows, so that
 * the rest of the report stays as it is. A page that was asked under a row that is no longer
 * there, or under rows read before something changed, is put right by reading the report
 * again from the top, and one asked of a report that was saved again since, by reading the
 * report as it is now. Anything else can be tried again where it is.
 */
export function PageFailure({ error, sourceKey, onRetry }: { error: unknown; sourceKey: string; onRetry: () => void }) {
  const queryClient = useQueryClient()
  const diagnostics = diagnosticsOf(error)
  const changed = revisionChangeOf(error)
  if (changed !== null) {
    return (
      <RevisionChanged
        report={changed.report}
        latest={changed.latest}
        says={`Not read: the report was saved again since it was opened here, and is at revision ${changed.latest} now.`}
      />
    )
  }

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
