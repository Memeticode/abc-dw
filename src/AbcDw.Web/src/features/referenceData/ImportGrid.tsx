import { memo, useRef, type Dispatch, type KeyboardEvent } from 'react'
import type { Column, ImportProblem } from '../../api/references'
import { CloseIcon, KeyIcon } from '../../components/icons'
import { isEmptyRow, isSeveralCells, type GridChange } from './importText'
import { describeKind, isNumeric } from './values'

interface ImportGridProps {
  /** The columns of the grid, in order: the ones rows can be given values for. */
  columns: Column[]
  keyColumns: string[]
  /** The text of each cell, row by row. An empty cell has no text. */
  rows: string[][]
  onChange: Dispatch<GridChange>
  /** What was found wrong, by the place of the row in the grid, counted from 0. */
  problems: ReadonlyMap<number, ImportProblem[]>
  disabled?: boolean
}

/**
 * A grid to type several rows into, a cell at a time, or to paste the cells of a spreadsheet
 * into: they fill the grid from the cell that has the cursor, to the right and down. There is
 * always an empty row at the end for the next one. Enter and the up and down arrows move from
 * row to row.
 */
export function ImportGrid({ columns, keyColumns, rows, onChange, problems, disabled = false }: ImportGridProps) {
  const table = useRef<HTMLTableElement>(null)

  // Enter does not send the form here: as in a spreadsheet, it goes on to the next row.
  const move = (row: number, column: number, event: KeyboardEvent<HTMLInputElement>) => {
    const to = event.key === 'Enter' || event.key === 'ArrowDown' ? row + 1 : event.key === 'ArrowUp' ? row - 1 : null
    if (to !== null) {
      event.preventDefault()
      table.current?.querySelector<HTMLInputElement>(`[data-cell="${to}-${column}"]`)?.focus()
    }
  }

  return (
    <div className="import-grid-wrap">
      <table className="import-grid" ref={table}>
        <thead>
          <tr>
            <th scope="col" className="import-row-number">
              <span className="visually-hidden">Row</span>
            </th>
            {columns.map((column) => (
              <th
                key={column.name}
                scope="col"
                className={isNumeric(column.dataKind) ? 'num' : undefined}
                title={column.isNullable ? undefined : 'A row needs a value in this column.'}
              >
                <span className="th-label">
                  {keyColumns.includes(column.name) && <KeyIcon />}
                  <span className="mono">{column.name}</span>
                  <span className="th-kind">
                    {describeKind(column)}
                    {!column.isNullable && ' · needs a value'}
                  </span>
                </span>
              </th>
            ))}
            <th scope="col" className="import-row-remove">
              <span className="visually-hidden">Remove</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {rows.map((cells, row) => (
            <GridRow
              key={row}
              row={row}
              cells={cells}
              columns={columns}
              problems={problems.get(row)}
              // The empty row at the end is the one to type into, so there is nothing of it to remove.
              canRemove={!(row === rows.length - 1 && isEmptyRow(cells))}
              disabled={disabled}
              onChange={onChange}
              onKey={move}
            />
          ))}
        </tbody>
      </table>
    </div>
  )
}

interface GridRowProps {
  row: number
  cells: string[]
  columns: Column[]
  problems: ImportProblem[] | undefined
  canRemove: boolean
  disabled: boolean
  onChange: Dispatch<GridChange>
  onKey: (row: number, column: number, event: KeyboardEvent<HTMLInputElement>) => void
}

/**
 * One row of the grid. It is drawn again only when something of its own changes, so typing
 * stays quick in a long grid: how it moves the cursor is the same from one drawing to the
 * next as far as the row can tell, since that reads only the table it is in.
 */
const GridRow = memo(
  function GridRow({ row, cells, columns, problems, canRemove, disabled, onChange, onKey }: GridRowProps) {
    // What is wrong with the row as a whole is said at its number, and what is wrong with a value at its cell.
    const ofRow = problems?.filter((problem) => problem.column === null) ?? []
    return (
      <tr>
        <th
          scope="row"
          className={ofRow.length > 0 ? 'import-row-number invalid' : 'import-row-number'}
          title={ofRow.length > 0 ? ofRow.map((problem) => problem.message).join(' ') : undefined}
        >
          {row + 1}
        </th>
        {columns.map((column, at) => {
          const ofCell = problems?.filter((problem) => problem.column === column.name) ?? []
          return (
            <td key={column.name}>
              <input
                type="text"
                data-cell={`${row}-${at}`}
                className={isNumeric(column.dataKind) ? 'num' : undefined}
                aria-label={`${column.name}, row ${row + 1}`}
                aria-invalid={ofCell.length > 0 || undefined}
                title={ofCell.length > 0 ? ofCell.map((problem) => problem.message).join(' ') : undefined}
                value={cells[at] ?? ''}
                disabled={disabled}
                autoComplete="off"
                spellCheck={false}
                onChange={(event) => onChange({ type: 'cell', row, column: at, text: event.target.value })}
                onPaste={(event) => {
                  const text = event.clipboardData.getData('text/plain')
                  if (isSeveralCells(text)) {
                    event.preventDefault()
                    onChange({ type: 'paste', row, column: at, text })
                  }
                }}
                onKeyDown={(event) => onKey(row, at, event)}
              />
            </td>
          )
        })}
        <td className="import-row-remove">
          <button
            type="button"
            className="icon-button"
            aria-label={`Remove row ${row + 1}`}
            title="Remove this row"
            disabled={disabled || !canRemove}
            onClick={() => onChange({ type: 'remove', row })}
          >
            <CloseIcon />
          </button>
        </td>
      </tr>
    )
  },
  (was, now) =>
    was.row === now.row &&
    was.cells === now.cells &&
    was.columns === now.columns &&
    was.problems === now.problems &&
    was.canRemove === now.canRemove &&
    was.disabled === now.disabled &&
    was.onChange === now.onChange,
)
