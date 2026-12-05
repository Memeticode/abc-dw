import type { Column, DataKind, NewColumn, Reference, RowSet, RowValues, Value } from '../../api/references'

// How the values of rows are shown, typed in, and told apart.

const numericKinds: ReadonlySet<DataKind> = new Set(['Int16', 'Int32', 'Int64', 'Float32', 'Float64', 'Decimal'])

/** Whether values of the kind are numbers, which are shown aligned to the right. */
export const isNumeric = (kind: DataKind) => numericKinds.has(kind)

/** Whether rows can be sorted on a column of the kind. */
export const isSortable = (kind: DataKind) => kind !== 'JSON' && kind !== 'Binary'

const wholeNumberKinds: ReadonlySet<DataKind> = new Set(['Int16', 'Int32', 'Int64'])

/** Whether a column of the kind can be an identity column. */
export const canBeIdentity = (kind: DataKind) => wholeNumberKinds.has(kind)

/**
 * The kind of a column in full: with its size, such as `String(20)` or `Decimal(10, 2)`, and
 * with a note when it is an identity column.
 */
export function describeKind(column: Column): string {
  const size =
    column.dataKind === 'String' && column.maxLength !== null
      ? `(${column.maxLength})`
      : column.dataKind === 'Decimal' && column.precision !== null
        ? `(${column.precision}, ${column.scale})`
        : ''
  return `${column.dataKind}${size}${column.isIdentity ? ', identity' : ''}`
}

/** The size of a column as it is typed into a form: digits, or nothing. */
export interface SizeDraft {
  maxLength: string
  precision: string
  scale: string
}

/** The size of a column that has had nothing typed for it yet. */
export const noSize: SizeDraft = { maxLength: '', precision: '', scale: '' }

/**
 * The size to ask the server for, for a column of a kind. What does not apply to the kind is
 * left out, whatever was typed before the kind was chosen.
 */
export function sizeToSend(dataKind: DataKind, size: SizeDraft): Pick<NewColumn, 'maxLength' | 'precision' | 'scale'> {
  const number = (digits: string) => (digits === '' ? null : Number(digits))
  return {
    maxLength: dataKind === 'String' ? number(size.maxLength) : null,
    precision: dataKind === 'Decimal' ? number(size.precision) : null,
    scale: dataKind === 'Decimal' ? number(size.scale) : null,
  }
}

/** A value as text to show. */
export function displayText(value: Value): string {
  return value === null ? 'null' : String(value)
}

/** A value as the text of a form field. Null is the empty field. */
export function toFieldText(value: Value): string {
  return value === null ? '' : String(value)
}

/**
 * The text of a form field as the value to send. The empty field is null, so a column that
 * does not allow null cannot be left empty. Text and JSON are sent exactly as typed; anything
 * else is sent without the spaces around it, and the server reads it as the column's kind.
 */
export function fromFieldText(text: string, column: Column): Value {
  if (column.dataKind === 'String' || column.dataKind === 'JSON') {
    return text === '' ? null : text
  }

  const trimmed = text.trim()
  if (trimmed === '') {
    return null
  }

  return column.dataKind === 'Boolean' ? trimmed === 'true' : trimmed
}

/** The values of one row of a row set, by column name. */
export function rowValues(rowSet: RowSet, row: Value[]): RowValues {
  return Object.fromEntries(rowSet.columns.map((column, index) => [column.name, row[index]]))
}

/** The key of a row: its values for the key columns of the reference. */
export function keyOf(reference: Reference, row: RowValues): RowValues {
  return Object.fromEntries(reference.keyColumns.map((column) => [column, row[column]]))
}

/** A key in words, such as `code = NO`. */
export function describeKey(key: RowValues): string {
  return Object.entries(key)
    .map(([column, value]) => `${column} = ${displayText(value)}`)
    .join(', ')
}

const momentFormat = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'medium' })

/** A moment, given as the API writes it, in the user's own date and time. */
export function formatMoment(iso: string): string {
  const moment = new Date(iso)
  return Number.isNaN(moment.getTime()) ? iso : momentFormat.format(moment)
}

/** One change to a row, as the audit table of a reference records it. */
export interface Change {
  /** The number of the change. A later change has a larger number. */
  id: string
  /** created, updated, deleted, or undeleted. */
  event: string
  /** When the change was made, as the API writes a moment. */
  at: string
  by: string | null
  comment: string | null
  /** The row after the change, or as it was just before it was removed. */
  values: RowValues
}

const auditPrefix = '__audit_'

/**
 * Reads rows of an audit table as changes, together with the columns of the reference that
 * the changes hold values for.
 */
export function readChanges(rowSet: RowSet): { columns: Column[]; changes: Change[] } {
  const columns = rowSet.columns.filter((column) => !column.name.startsWith(auditPrefix))
  const changes = rowSet.rows.map((row) => {
    const all = rowValues(rowSet, row)
    const text = (name: string) => (all[`${auditPrefix}${name}`] === null ? null : String(all[`${auditPrefix}${name}`]))
    return {
      id: text('event_id') ?? '',
      event: text('event') ?? '',
      at: text('event_at') ?? '',
      by: text('event_by'),
      comment: text('event_comment'),
      values: Object.fromEntries(columns.map((column) => [column.name, all[column.name]])),
    }
  })
  return { columns, changes }
}
