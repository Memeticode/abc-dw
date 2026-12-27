import type { ReportError } from '../../api/reports'

/**
 * Everything that is wrong with a report, each with where it is in the definition and what
 * to put right, in the order of the report.
 */
export function ReportErrors({ errors, says }: { errors: ReportError[]; says: string }) {
  return (
    <div className="note error report-errors" role="alert">
      <p>{says}</p>
      <ul>
        {errors.map((error, index) => (
          <li key={index}>
            <span className="mono">{error.path}</span>
            <span>{error.message}</span>
          </li>
        ))}
      </ul>
    </div>
  )
}
