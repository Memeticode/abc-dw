import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import {
  getRows,
  queryKeys,
  type Filter,
  type Reference,
  type RowsRequest,
  type RowValues,
  type Sort,
} from '../../api/references'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import {
  ArrowDownIcon,
  ArrowUpIcon,
  HistoryIcon,
  KeyIcon,
  PencilIcon,
  PlusIcon,
  RowsIcon,
  TrashIcon,
  UploadIcon,
} from '../../components/icons'
import { Pager } from '../../components/Pager'
import { FilterBar } from './FilterBar'
import { HistoryDialog } from './HistoryDialog'
import { ImportDialog } from './ImportDialog'
import { RemoveRowDialog } from './RemoveRowDialog'
import { RowDialog } from './RowDialog'
import { ValueCell } from './ValueField'
import { describeKey, isNumeric, isSortable, keyOf, rowValues } from './values'

/**
 * The rows of a reference: a page of them at a time, sorted and filtered, with the ways to
 * change them: one row at a time, or many at once, typed or pasted into a grid or read from a file.
 */
export function RowsTab({ reference }: { reference: Reference }) {
  const [pageSize, setPageSize] = useState(50)
  const [page, setPage] = useState(0)
  const [sort, setSort] = useState<Sort | null>(null)
  const [filters, setFilters] = useState<Filter[]>([])

  // The row a dialog is open for. `editing` with no row is the dialog that adds one.
  const [editing, setEditing] = useState<{ row: RowValues | null } | null>(null)
  const [removing, setRemoving] = useState<RowValues | null>(null)
  const [historyOf, setHistoryOf] = useState<RowValues | null>(null)

  // Where many rows at once are being brought in from, while the dialog for that is open.
  const [importingFrom, setImportingFrom] = useState<'grid' | 'file' | null>(null)

  const request: RowsRequest = { limit: pageSize, offset: page * pageSize, sort, filters }
  const rows = useQuery({
    queryKey: queryKeys.rows(reference, request),
    queryFn: () => getRows(reference.id, request),
    // The page on screen stays while the next one is read, so the table does not flicker.
    placeholderData: keepPreviousData,
  })

  // Removing the last row of the last page leaves that page empty. The page is then moved
  // back to the new last page while rendering, which React does again at once with the new
  // page, before anything is shown.
  const total = rows.data?.totalRowCount
  if (total !== undefined && !rows.isPlaceholderData && page > 0 && page * pageSize >= total) {
    setPage(Math.max(0, Math.ceil(total / pageSize) - 1))
  }

  const toggleSort = (column: string) => {
    // Ascending, then descending, then back to the order of the key.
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
      {/* The ways to change the rows first, and under them the filters of what is shown. */}
      <div className="toolbar stacked">
        <div className="toolbar-actions">
          <button type="button" className="button primary for-change" onClick={() => setEditing({ row: null })}>
            <PlusIcon />
            Add row
          </button>
          <button
            type="button"
            className="button for-change"
            title="Type several rows into a grid, or paste them from a spreadsheet"
            onClick={() => setImportingFrom('grid')}
          >
            <RowsIcon />
            Add rows
          </button>
          <button
            type="button"
            className="button for-change"
            title="Bring in the rows of a CSV file"
            onClick={() => setImportingFrom('file')}
          >
            <UploadIcon />
            Import file
          </button>
        </div>
        <FilterBar
          columns={reference.columns}
          filters={filters}
          onChange={(next) => {
            setFilters(next)
            setPage(0)
          }}
        />
      </div>

      {rows.isPending ? (
        <Loading label="Loading rows…" />
      ) : rows.isError ? (
        <div className="pad">
          <ErrorNote error={rows.error} onRetry={() => rows.refetch()} />
        </div>
      ) : rows.data.rows.length === 0 ? (
        <EmptyState title={filters.length > 0 ? 'No row meets the filters' : 'This reference has no rows yet'}>
          {filters.length > 0 ? (
            <button type="button" className="button" onClick={() => setFilters([])}>
              Clear the filters
            </button>
          ) : (
            <div className="empty-state-actions">
              <button type="button" className="button primary for-change" onClick={() => setEditing({ row: null })}>
                <PlusIcon />
                Add the first row
              </button>
              <button type="button" className="button for-change" onClick={() => setImportingFrom('grid')}>
                <RowsIcon />
                Add rows
              </button>
              <button type="button" className="button for-change" onClick={() => setImportingFrom('file')}>
                <UploadIcon />
                Import file
              </button>
            </div>
          )}
        </EmptyState>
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
                        {reference.keyColumns.includes(column.name) && <KeyIcon />}
                        <span>{column.name}</span>
                        <span className="th-kind">{column.dataKind}</span>
                        {sorted && (sort.descending ? <ArrowDownIcon /> : <ArrowUpIcon />)}
                      </button>
                    </th>
                  )
                })}
                <th scope="col" className="actions">
                  <span className="visually-hidden">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {rows.data.rows.map((row) => {
                const values = rowValues(rows.data, row)
                const key = describeKey(keyOf(reference, values))
                return (
                  <tr key={key}>
                    {rows.data.columns.map((column, index) => (
                      <ValueCell key={column.name} column={column} value={row[index]} />
                    ))}
                    <td className="actions">
                      <button
                        type="button"
                        className="icon-button for-change"
                        aria-label={`Edit the row ${key}`}
                        title="Edit"
                        onClick={() => setEditing({ row: values })}
                      >
                        <PencilIcon />
                      </button>
                      <button
                        type="button"
                        className="icon-button"
                        aria-label={`Show the history of the row ${key}`}
                        title="History"
                        onClick={() => setHistoryOf(values)}
                      >
                        <HistoryIcon />
                      </button>
                      <button
                        type="button"
                        className="icon-button danger for-change"
                        aria-label={`Remove the row ${key}`}
                        title="Remove"
                        onClick={() => setRemoving(values)}
                      >
                        <TrashIcon />
                      </button>
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      )}

      {total !== undefined && (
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

      {editing && <RowDialog reference={reference} row={editing.row} onClose={() => setEditing(null)} />}
      {removing && <RemoveRowDialog reference={reference} row={removing} onClose={() => setRemoving(null)} />}
      {historyOf && <HistoryDialog reference={reference} row={historyOf} onClose={() => setHistoryOf(null)} />}
      {importingFrom && (
        <ImportDialog reference={reference} from={importingFrom} onClose={() => setImportingFrom(null)} />
      )}
    </div>
  )
}
