import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useState, type ReactNode } from 'react'
import type { RowsPageRequest } from '../../api/dataSources'
import type { RowSet, Sort } from '../../api/references'
import { ErrorNote, Loading } from '../../components/Feedback'
import { ArrowDownIcon, ArrowUpIcon } from '../../components/icons'
import { Pager } from '../../components/Pager'
import { ValueCell } from '../referenceData/ValueField'
import { isNumeric, isSortable } from '../referenceData/values'

interface PagedRowsProps {
  /** The key the answer for a page is kept under. */
  keyOf: (request: RowsPageRequest) => readonly unknown[]
  /** Reads a page. */
  read: (request: RowsPageRequest) => Promise<RowSet>
  /** What is said in place of the rows when there are none. */
  empty: ReactNode
}

/**
 * Rows that are only shown, such as those of a dataset or of a table that is not registered:
 * a page at a time, in an order that can be chosen. The rows belong to whatever supplies them.
 */
export function PagedRows({ keyOf, read, empty }: PagedRowsProps) {
  const [pageSize, setPageSize] = useState(50)
  const [page, setPage] = useState(0)
  const [sort, setSort] = useState<Sort | null>(null)

  const request: RowsPageRequest = { limit: pageSize, offset: page * pageSize, sort }
  const rows = useQuery({
    queryKey: keyOf(request),
    queryFn: () => read(request),
    // The page on screen stays while the next one is read, so the table does not flicker.
    placeholderData: keepPreviousData,
    // The rows are someone else's and change without AbcDw knowing, so they are read each time.
    staleTime: 0,
  })

  // Rows can go while a later page is open. The page is then moved back to the new last
  // page while rendering, which React does again at once, before anything is shown.
  const total = rows.data?.totalRowCount
  if (total !== undefined && !rows.isPlaceholderData && page > 0 && page * pageSize >= total) {
    setPage(Math.max(0, Math.ceil(total / pageSize) - 1))
  }

  const toggleSort = (column: string) => {
    // Ascending, then descending, then back to the order the rows come in.
    setSort((current) =>
      current?.column !== column
        ? { column, descending: false }
        : current.descending
          ? null
          : { column, descending: true },
    )
    setPage(0)
  }

  return (
    <div className="tab-content">
      {rows.isPending ? (
        <Loading label="Reading rows…" />
      ) : rows.isError ? (
        <div className="pad">
          <ErrorNote error={rows.error} onRetry={() => rows.refetch()} />
        </div>
      ) : rows.data.rows.length === 0 ? (
        empty
      ) : (
        <div className={`table-wrap${rows.isPlaceholderData ? ' stale' : ''}`}>
          <table className="grid">
            <thead>
              <tr>
                {rows.data.columns.map((column) => {
                  const sorted = sort?.column === column.name
                  return (
                    <th
                      key={column.name}
                      scope="col"
                      className={isNumeric(column.dataKind) ? 'num' : undefined}
                      aria-sort={sorted ? (sort.descending ? 'descending' : 'ascending') : undefined}
                    >
                      <button
                        type="button"
                        className="th-button"
                        disabled={!isSortable(column.dataKind)}
                        title={isSortable(column.dataKind) ? `Sort by ${column.name}` : undefined}
                        onClick={() => toggleSort(column.name)}
                      >
                        <span>{column.name}</span>
                        <span className="th-kind">{column.dataKind}</span>
                        {sorted && (sort.descending ? <ArrowDownIcon /> : <ArrowUpIcon />)}
                      </button>
                    </th>
                  )
                })}
              </tr>
            </thead>
            <tbody>
              {rows.data.rows.map((row, index) => (
                // The rows have no key, so a row is told apart by where it is on the page.
                <tr key={index}>
                  {rows.data.columns.map((column, cell) => (
                    <ValueCell key={column.name} column={column} value={row[cell]} />
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {total !== undefined && !rows.isError && (
        <Pager
          page={page}
          pageSize={pageSize}
          total={total}
          noun="rows"
          onPage={setPage}
          onPageSize={(size) => {
            setPageSize(size)
            setPage(0)
          }}
        />
      )}
    </div>
  )
}
