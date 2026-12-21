import { isShape, kindAndSize, type DataKind } from '../../api/dataKinds'
import type { Column, NewColumn, Reference, RowSet, RowValues, Value } from '../../api/references'

// How the values of rows are shown, typed in, and told apart.

const numericKinds: ReadonlySet<DataKind> = new Set(['Int16', 'Int32', 'Int64', 'Float32', 'Float64', 'Decimal'])

/** Whether values of the kind are numbers, which are shown aligned to the right. */
export const isNumeric = (kind: DataKind) => numericKinds.has(kind)

/** Whether rows can be sorted on a column of the kind. */
export const isSortable = (kind: DataKind) => kind !== 'JSON' && kind !== 'Binary' && !isShape(kind)

const wholeNumberKinds: ReadonlySet<DataKind> = new Set(['Int16', 'Int32', 'Int64'])

/** Whether a column of the kind can be an identity column. */
export const canBeIdentity = (kind: DataKind) => wholeNumberKinds.has(kind)

/**
 * The kinds a column of a kind can become: the ones the server converts to in the same way
 * on every database, keeping every value. The server decides; this only keeps a form from
 * offering what it would refuse.
 */
const kindChanges: Partial<Record<DataKind, DataKind[]>> = {
  Int16: ['Int32', 'Int64', 'Decimal', 'String'],
  Int32: ['Int16', 'Int64', 'Decimal', 'String'],
  Int64: ['Int16', 'Int32', 'Decimal', 'String'],
  Float32: ['Float64'],
  Date: ['DateTime'],
}

/** The kinds a column of a kind can be changed to, other than staying what it is. */
export const kindsFrom = (kind: DataKind): DataKind[] => kindChanges[kind] ?? []

/**
 * The kind of a column in full: with its size, such as `String(20)` or `Decimal(10, 2)`, and
 * with a note when it is an identity column that says where it starts and how it goes on
 * when that is not from 1 by 1.
 */
export function describeKind(column: Column): string {
  const kind = kindAndSize(column.dataKind, column.maxLength, column.precision, column.scale)
  if (!column.isIdentity) {
    return kind
  }

  const seed = column.identitySeed ?? '1'
  const increment = column.identityIncrement ?? '1'
  return seed === '1' && increment === '1' ? `${kind}, identity` : `${kind}, identity from ${seed} by ${increment}`
}

/**
 * What a change does to a column, as a sentence for each thing that differs. Empty when the
 * change asks for what the column already is.
 */
export function describeAlteration(column: Column, to: NewColumn): string[] {
  const sentences: string[] = []
  if (to.name !== column.name) {
    sentences.push(`It is renamed to ${to.name}.`)
  }

  // A decimal column that asks for no size gets the one a new column gets.
  const asked = kindAndSize(
    to.dataKind,
    to.maxLength ?? null,
    to.dataKind === 'Decimal' ? (to.precision ?? 38) : null,
    to.dataKind === 'Decimal' ? (to.scale ?? 10) : null,
  )
  if (asked !== kindAndSize(column.dataKind, column.maxLength, column.precision, column.scale)) {
    sentences.push(`It becomes ${asked}.`)
  }

  if (to.isNullable !== column.isNullable) {
    sentences.push(to.isNullable ? 'It allows null from now on.' : 'It stops allowing null.')
  }

  const comment = commentToSend(to.comment ?? '')
  if (comment !== column.comment) {
    sentences.push(
      comment === null
        ? 'Its comment is taken away.'
        : column.comment === null
          ? `It is given the comment “${comment}”.`
          : `Its comment becomes “${comment}”.`,
    )
  }

  return sentences
}

/** A comment as it is sent: without spaces around it, and null when nothing is left. */
export const commentToSend = (comment: string) => (comment.trim() === '' ? null : comment.trim())

/** The size of a column as it is typed into a form: digits, or nothing. */
export interface SizeDraft {
  maxLength: string
  precision: string
  scale: string
}

/** The size of a column that has had nothing typed for it yet. */
export const noSize: SizeDraft = { maxLength: '', precision: '', scale: '' }

/** The size a column has, as it is shown in a form for changing it. */
export const sizeOf = (column: Column): SizeDraft => ({
  maxLength: column.maxLength?.toString() ?? '',
  precision: column.precision?.toString() ?? '',
  scale: column.scale?.toString() ?? '',
})

/** Where an identity column starts and how it goes on, as typed into a form: whole numbers, or nothing. */
export interface IdentityDraft {
  seed: string
  increment: string
}

/** An identity column that has had nothing typed for it yet, which starts at 1 and goes up by 1. */
export const noIdentity: IdentityDraft = { seed: '', increment: '' }

/** What is typed for a whole number: digits, with a minus sign in front for a negative one. */
export const wholeNumberOf = (text: string) => (text.trimStart().startsWith('-') ? '-' : '') + text.replace(/\D/g, '')

/**
 * The identity settings to ask the server for. They are sent as the digits that were typed,
 * never as numbers, so that a large one arrives exactly. A lone minus sign counts as nothing.
 */
export function identityToSend(
  isIdentity: boolean,
  identity: IdentityDraft,
): Pick<NewColumn, 'isIdentity' | 'identitySeed' | 'identityIncrement'> {
  const digits = (text: string) => (text === '' || text === '-' ? null : text)
  return {
    isIdentity,
    identitySeed: isIdentity ? digits(identity.seed) : null,
    identityIncrement: isIdentity ? digits(identity.increment) : null,
  }
}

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
