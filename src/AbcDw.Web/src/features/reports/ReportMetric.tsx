import { useQuery } from '@tanstack/react-query'
import {
  getReportPage,
  reportKeys,
  type MetricElement,
  type PageRequest,
  type ReportSource,
  type ReportValues,
} from '../../api/reports'
import { PageFailure } from './PageFailure'
import { valueText } from './words'

/**
 * One number of a report under its title: the output of the one row its node gives. A
 * number there is none of is shown as such, and not as zero.
 */
export function ReportMetric({
  element,
  source,
  sourceKey,
  values,
}: {
  element: MetricElement
  source: ReportSource
  sourceKey: string
  /** What is set of the parameters that narrow its query. */
  values?: ReportValues
}) {
  const request: PageRequest = { query: element.query, node: element.node, ancestors: [], offset: 0, limit: 1, values }
  const page = useQuery({
    queryKey: reportKeys.page(sourceKey, request),
    queryFn: () => getReportPage(source, request),
    staleTime: 0,
  })

  const kind = page.data?.columns.find((column) => column.id === element.output)?.kind ?? null
  const text = page.data === undefined ? null : valueText(page.data.rows[0]?.values[element.output], kind, element.format)
  return (
    <figure className="panel report-metric" aria-label={element.title}>
      <figcaption>{element.title}</figcaption>
      {page.isPending ? (
        <p className="report-metric-value muted" role="status">
          …
        </p>
      ) : page.isError ? (
        <PageFailure error={page.error} sourceKey={sourceKey} onRetry={() => void page.refetch()} />
      ) : text === null ? (
        <p className="report-metric-value muted" title="There is no value">
          —
        </p>
      ) : (
        <p className="report-metric-value">{text}</p>
      )}
    </figure>
  )
}
