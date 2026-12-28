import { useInfiniteQuery } from '@tanstack/react-query'
import { useState } from 'react'
import {
  getReportPage,
  reportKeys,
  type PageRequest,
  type ReportPage,
  type ReportSource,
  type ReportValues,
  type RowKey,
  type TableElement,
} from '../../api/reports'
import { Loading } from '../../components/Feedback'
import { ChevronRightIcon } from '../../components/icons'
import { PageFailure } from './PageFailure'
import { isNumber, valueText } from './words'

/** How many rows of a level are read at a time. */
const pageSize = 50

/** A row as the level it is under asks for it: the node it is a row of, and what tells it from the other rows. */
const keyOf = (identity: RowKey['identity']) => JSON.stringify(identity)

/**
 * The rows of one level of a table: under no row for the first level, and under the row
 * that was opened for each level after it. The rows are read a page at a time, and a row
 * opens into the rows of the next level, which are asked for with the row's identity as the
 * page gave it and with the version of that page.
 */
function Level({
  table,
  at,
  ancestors,
  version,
  source,
  sourceKey,
  values,
}: {
  table: TableElement
  /** Which level of the table, counted from 0. */
  at: number
  /** The rows this level is under, from the first level down. */
  ancestors: RowKey[]
  /** The version of the page the row above was read on. */
  version?: string
  source: ReportSource
  sourceKey: string
  /** What is set of the parameters that narrow the query: the same at every level. */
  values?: ReportValues
}) {
  const level = table.levels[at]
  const opens = at + 1 < table.levels.length
  const [open, setOpen] = useState<ReadonlySet<string>>(new Set())
  const request: PageRequest = { query: table.query, node: level.node, ancestors, offset: 0, limit: pageSize, values }
  const pages = useInfiniteQuery({
    queryKey: reportKeys.page(sourceKey, request),
    queryFn: ({ pageParam }) => getReportPage(source, { ...request, offset: pageParam, version }),
    initialPageParam: 0,
    getNextPageParam: (last: ReportPage) => (last.hasMore ? last.offset + last.limit : undefined),
    staleTime: 0,
  })

  if (pages.isPending) {
    return <Loading label="Reading the rows…" />
  }

  // Rows that were read stay where they are when more of them cannot be: nothing is added to them, and why is said under them.
  if (pages.isLoadingError) {
    return <PageFailure error={pages.error} sourceKey={sourceKey} onRetry={() => void pages.refetch()} />
  }

  const kinds = new Map(pages.data.pages[0].columns.map((column) => [column.id, column.kind]))
  const rows = pages.data.pages.flatMap((page) => page.rows.map((row) => ({ row, version: page.version ?? undefined })))
  if (rows.length === 0) {
    return <p className="muted report-empty">There are no rows.</p>
  }

  const toggle = (key: string) => {
    const next = new Set(open)
    if (!next.delete(key)) {
      next.add(key)
    }

    setOpen(next)
  }

  return (
    <>
      <table className="grid report-grid" aria-label={at === 0 ? table.title : `${table.title}, level ${at + 1}`}>
        <thead>
          <tr>
            {opens && <th className="report-opener" />}
            {level.columns.map((column) => (
              <th key={column.output} scope="col" className={isNumber(kinds.get(column.output) ?? null) ? 'num' : undefined}>
                <span className="th-label">{column.label}</span>
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map(({ row, version: readAt }) => {
            const key = keyOf(row.identity)
            const isOpen = open.has(key)
            const first = valueText(row.values[level.columns[0].output], kinds.get(level.columns[0].output) ?? null, undefined)
            return [
              <tr key={key} className={isOpen ? 'report-row open' : 'report-row'}>
                {opens && (
                  <td className="report-opener">
                    <button
                      type="button"
                      className={isOpen ? 'tree-toggle open' : 'tree-toggle'}
                      aria-expanded={isOpen}
                      aria-label={`${isOpen ? 'Close' : 'Open'} ${first ?? 'the row with no value'}`}
                      onClick={() => toggle(key)}
                    >
                      <ChevronRightIcon />
                    </button>
                  </td>
                )}
                {level.columns.map((column) => {
                  const kind = kinds.get(column.output) ?? null
                  const text = valueText(row.values[column.output], kind, column.format)
                  return (
                    <td key={column.output} className={isNumber(kind) ? 'num' : undefined}>
                      {text ?? (
                        <span className="null" title="There is no value">
                          —
                        </span>
                      )}
                    </td>
                  )
                })}
              </tr>,
              isOpen && (
                <tr key={`${key} under`} className="report-under">
                  <td colSpan={level.columns.length + 1}>
                    <Level
                      table={table}
                      at={at + 1}
                      ancestors={[...ancestors, { node: level.node, identity: row.identity }]}
                      version={readAt}
                      source={source}
                      sourceKey={sourceKey}
                      values={values}
                    />
                  </td>
                </tr>
              ),
            ]
          })}
        </tbody>
      </table>
      {pages.isError ? (
        <PageFailure
          error={pages.error}
          sourceKey={sourceKey}
          onRetry={() => void (pages.isFetchNextPageError ? pages.fetchNextPage() : pages.refetch())}
        />
      ) : (
        pages.hasNextPage && (
          <button
            type="button"
            className="button small report-more"
            disabled={pages.isFetchingNextPage}
            onClick={() => void pages.fetchNextPage()}
          >
            {pages.isFetchingNextPage ? 'Reading…' : 'Show more rows'}
          </button>
        )
      )}
    </>
  )
}

/**
 * A table of a report: the rows of the root of its query, each of which opens into the rows
 * of the next level under it, as far as the table has levels. Nothing is worked out here:
 * every value, shares of a row above among them, is as the query gave it.
 */
export function ReportTable({
  element,
  source,
  sourceKey,
  values,
}: {
  element: TableElement
  source: ReportSource
  sourceKey: string
  /** What is set of the parameters that narrow its query. */
  values?: ReportValues
}) {
  return (
    <section className="panel report-table" aria-label={element.title}>
      <h3>{element.title}</h3>
      <div className="report-table-rows">
        <Level table={element} at={0} ancestors={[]} source={source} sourceKey={sourceKey} values={values} />
      </div>
    </section>
  )
}
