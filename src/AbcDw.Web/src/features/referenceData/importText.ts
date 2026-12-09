import type { DataKind } from '../../api/dataKinds'
import type { Column, CsvOptions } from '../../api/references'

// What bringing in many rows needs beside its dialog: the rows of the grid they are typed
// into, taking pasted text apart into cells, and reading a file as text.

/** The most rows the grid holds. More than that come in a file. */
export const maxGridRows = 1000

/** How many rows the grid has before anything is typed. */
const rowsAtFirst = 5

/** The largest file that is read, in bytes. */
const maxFileBytes = 20 * 1024 * 1024

/** The columns rows can be given values for: all but the ones the database fills in. */
export const writableColumns = (columns: Column[]) => columns.filter((column) => !column.isIdentity)

// The grid

const emptyRow = (width: number): string[] => Array.from({ length: width }, () => '')

/** Whether no cell of a row has anything in it. */
export const isEmptyRow = (row: string[]) => row.every((cell) => cell === '')

/** The rows of a grid nothing has been typed into. */
export const emptyGrid = (width: number): string[][] => Array.from({ length: rowsAtFirst }, () => emptyRow(width))

/**
 * The rows with an empty one after the last that has something in it, so there is always a
 * row to type the next one into, for as long as the grid has room.
 */
function withSpareRow(rows: string[][], width: number): string[][] {
  const last = rows.at(-1)
  return (last === undefined || !isEmptyRow(last)) && rows.length < maxGridRows ? [...rows, emptyRow(width)] : rows
}

/** The grid: the text of each cell, row by row, and what could not be taken of the last thing pasted. */
export interface Grid {
  /** The rows, each with a text for every column. An empty cell has no text. There is always at least one row. */
  rows: string[][]
  /** What was left out of what was pasted last, in words, or null when all of it went in. */
  note: string | null
}

/** A change to the grid. */
export type GridChange =
  | { type: 'cell'; row: number; column: number; text: string }
  | { type: 'remove'; row: number }
  /** Text copied from a spreadsheet, pasted with the cursor in a cell. */
  | { type: 'paste'; row: number; column: number; text: string }
  | { type: 'clear' }

/** Whether pasted text is more than one cell. One cell is pasted as into any field: a spreadsheet ends even that with a line break. */
export const isSeveralCells = (text: string) => /[\t\r\n]/.test(text.replace(/\r?\n$/, ''))

/** The grid after a change. It keeps an empty row at its end for the next row to be typed into. */
export function changeGrid(grid: Grid, change: GridChange): Grid {
  const width = grid.rows[0].length
  switch (change.type) {
    case 'cell':
      return {
        rows: withSpareRow(
          grid.rows.map((cells, at) =>
            at === change.row ? cells.map((cell, across) => (across === change.column ? change.text : cell)) : cells,
          ),
          width,
        ),
        note: grid.note,
      }
    case 'remove': {
      const rest = grid.rows.filter((_, at) => at !== change.row)
      return { rows: withSpareRow(rest, width), note: null }
    }
    case 'paste': {
      const pasted = pasteInto(grid.rows, width, change.row, change.column, parseCells(change.text))
      const notes = [
        pasted.cellsLeftOut > 0 &&
          `${pasted.cellsLeftOut.toLocaleString()} ${pasted.cellsLeftOut === 1 ? 'cell was' : 'cells were'} left out, ` +
            'having no column to go into to the right of the last one.',
        pasted.rowsLeftOut > 0 &&
          `${pasted.rowsLeftOut.toLocaleString()} ${pasted.rowsLeftOut === 1 ? 'row was' : 'rows were'} left out: the ` +
            `grid holds ${maxGridRows.toLocaleString()} rows. More than that come in a file.`,
      ].filter((note) => note !== false)
      return { rows: pasted.rows, note: notes.length > 0 ? notes.join(' ') : null }
    }
    case 'clear':
      return { rows: emptyGrid(width), note: null }
  }
}

/** What pasting cells into a grid came to. */
interface Pasted {
  rows: string[][]
  /** How many cells had no column to go into, to the right of the last one. */
  cellsLeftOut: number
  /** How many rows had no room, below the last row the grid can hold. */
  rowsLeftOut: number
}

/**
 * Puts pasted cells into the rows of a grid, from one cell on: to the right of it and down,
 * adding rows as they are needed. What does not fit is left out and counted.
 */
function pasteInto(rows: string[][], width: number, row: number, column: number, cells: string[][]): Pasted {
  const next = rows.map((each) => each)
  let cellsLeftOut = 0
  let rowsLeftOut = 0
  cells.forEach((pasted, down) => {
    const at = row + down
    if (at >= maxGridRows) {
      rowsLeftOut++
      return
    }

    while (next.length <= at) {
      next.push(emptyRow(width))
    }

    const filled = [...next[at]]
    pasted.forEach((text, across) => {
      if (column + across < width) {
        filled[column + across] = text
      } else if (text !== '') {
        cellsLeftOut++
      }
    })
    next[at] = filled
  })

  return { rows: withSpareRow(next, width), cellsLeftOut, rowsLeftOut }
}

/**
 * Takes text that was copied from a spreadsheet apart into rows of cells: a row to a line, and
 * the cells of a row set apart by tabs. A cell that holds a tab, a line break, or a quote
 * arrives in quotes, with each quote inside it written twice.
 */
export function parseCells(text: string): string[][] {
  const endsCell = (at: number) => at >= text.length || text[at] === '\t' || text[at] === '\n' || text[at] === '\r'
  const rows: string[][] = []
  let row: string[] = []
  let at = 0

  while (at < text.length) {
    const quoted = text[at] === '"' ? readQuoted(text, at) : null
    if (quoted !== null && endsCell(quoted.end)) {
      row.push(quoted.value)
      at = quoted.end
    } else {
      // A quote that does not go round the whole cell is a character like any other.
      let end = at
      while (!endsCell(end)) {
        end++
      }

      row.push(text.slice(at, end))
      at = end
    }

    if (text[at] === '\t') {
      at++
      if (at >= text.length) {
        row.push('')
      }

      continue
    }

    at += text[at] === '\r' && text[at + 1] === '\n' ? 2 : 1
    rows.push(row)
    row = []
  }

  if (row.length > 0) {
    rows.push(row)
  }

  return rows
}

/** The cell in quotes that starts at a place in text, and where it ends. Null when its quote is never closed. */
function readQuoted(text: string, start: number): { value: string; end: number } | null {
  let value = ''
  let at = start + 1
  while (at < text.length) {
    if (text[at] !== '"') {
      value += text[at]
      at++
    } else if (text[at + 1] === '"') {
      value += '"'
      at += 2
    } else {
      return { value, end: at + 1 }
    }
  }

  return null
}

// A file

/** A file that was chosen, with its text. */
export interface ChosenFile {
  name: string
  size: number
  text: string
}

/** The delimiters a file can be said to have: one the server finds, one of the usual four, or another character. */
export type DelimiterChoice = 'found' | ',' | ';' | '\t' | '|' | 'other'

/** How a file is to be read, as it is chosen in the dialog. */
export interface FileSettings {
  delimiter: DelimiterChoice
  /** The delimiter when it is none of the usual ones: one character once it is typed. */
  otherDelimiter: string
  /** The quote: the double one, the single one, or nothing when the file uses none. */
  quote: '"' | "'" | ''
  hasHeader: boolean
}

/** How a file is read unless something else is chosen. */
export const usualFileSettings: FileSettings = { delimiter: 'found', otherDelimiter: '', quote: '"', hasHeader: true }

/** Whether the settings say enough to read a file with: another delimiter has to be typed. */
export const canReadWith = (settings: FileSettings) => settings.delimiter !== 'other' || settings.otherDelimiter.length === 1

/** The settings as the API takes them. */
export function csvOptionsOf(settings: FileSettings): CsvOptions {
  const delimiter =
    settings.delimiter === 'found' ? undefined : settings.delimiter === 'other' ? settings.otherDelimiter : settings.delimiter
  return { delimiter, quote: settings.quote, hasHeader: settings.hasHeader }
}

/** A delimiter in words, such as `a semicolon`. */
export function delimiterName(delimiter: string): string {
  switch (delimiter) {
    case ',':
      return 'a comma'
    case ';':
      return 'a semicolon'
    case '\t':
      return 'a tab'
    case '|':
      return 'a bar'
    default:
      return `the character ${delimiter}`
  }
}

/** A size in bytes as it is said of a file, such as `12 KB`. */
export function fileSize(bytes: number): string {
  return bytes < 1024
    ? `${bytes} bytes`
    : bytes < 1024 * 1024
      ? `${Math.round(bytes / 1024).toLocaleString()} KB`
      : `${(bytes / (1024 * 1024)).toFixed(1)} MB`
}

/**
 * Reads a file as text. It is read as UTF-8, or as UTF-16 when it starts with the mark that
 * says so. A file that is neither is refused: its letters would come out wrong with nothing
 * to show for it.
 */
export async function readFileText(file: File): Promise<string> {
  if (file.size > maxFileBytes) {
    throw new Error(`The file is ${fileSize(file.size)}. The largest that can be read here is ${fileSize(maxFileBytes)}.`)
  }

  const bytes = new Uint8Array(await file.arrayBuffer())
  const encoding =
    bytes[0] === 0xff && bytes[1] === 0xfe ? 'utf-16le' : bytes[0] === 0xfe && bytes[1] === 0xff ? 'utf-16be' : 'utf-8'
  try {
    return new TextDecoder(encoding, { fatal: true }).decode(bytes)
  } catch {
    throw new Error(
      'The file is not written as UTF-8, so its letters cannot be read for certain. Save it as UTF-8 and choose it ' +
        'again. In Excel that is the file type "CSV UTF-8".',
    )
  }
}

// How values are written

const written: Partial<Record<DataKind, string>> = {
  Boolean: 'true or false',
  Date: 'a date as 2026-03-31',
  Time: 'a time as 13:45:00',
  DateTime: 'a date and time as 2026-03-31T13:45:00',
  DateTimeOffset: 'a moment as 2026-03-31T13:45:00+00:00',
  Decimal: 'a number with a point before its decimals, as 12.5',
  Float32: 'a number with a point before its decimals, as 12.5',
  Float64: 'a number with a point before its decimals, as 12.5',
  Uuid: 'a UUID as 0f8fad5b-d9cb-469f-a165-70867728950e',
  Binary: 'binary values in base64',
}

/** How the values of some columns are written, for the kinds that can be written in more than one way. */
export function howWritten(columns: Column[]): string[] {
  return [...new Set(columns.map((column) => written[column.dataKind]).filter((each) => each !== undefined))]
}
