import type { ReportFormat, ReportValue } from '../../api/reports'
import type { ValueKind } from '../../api/semantic'

// The addresses of the Reports feature, and how a value of the data is written where a report shows it.

export const reportsPath = '/reports'

/** Where a new report is written. */
export const newReportPath = `${reportsPath}/new`

/** Where a kept report is shown. It is apart from the address above, so that a report may be called anything. */
export const reportPath = (id: string) => `${reportsPath}/view/${encodeURIComponent(id)}`

/** Whether values of a kind are numbers, which stand to the right in a column. */
export const isNumber = (kind: ValueKind | null) => kind === 'integer' || kind === 'number'

const calendarDay = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeZone: 'UTC' })

/** A day that is written as `2026-03-02`, as a reader's language writes one. It is a day of the calendar, the same wherever it is read. */
export function dayText(day: string): string {
  const read = new Date(`${day}T00:00:00Z`)
  return Number.isNaN(read.getTime()) ? day : calendarDay.format(read)
}

const whole = new Intl.NumberFormat(undefined, { maximumFractionDigits: 0 })
const decimal = new Intl.NumberFormat(undefined, { maximumFractionDigits: 10 })
const percent = new Intl.NumberFormat(undefined, { style: 'percent', maximumFractionDigits: 2 })

/** A number as the API writes it: digits, with a point at most, and an exponent at most. */
const written = /^(-?)(\d+)(?:\.(\d+))?(?:[eE]([+-]?\d+))?$/

/**
 * Whether a number given as text is formatted from its digits here. Browsers since 2023 do
 * so. One before them reads the text as a number of its own first, which holds some sixteen
 * digits and rounds what is longer.
 */
const formatsDigits = (() => {
  try {
    const probe = new Intl.NumberFormat('en-US', { useGrouping: false, maximumFractionDigits: 2 })
    return probe.format('9007199254740993.25') === '9007199254740993.25'
  } catch {
    return false
  }
})()

/**
 * A number that is written as text, written plainly, digit for digit: no exponent, no
 * zeros that say nothing, and its point moved to the right by as many places as said, which
 * is how a share becomes a percentage without being worked out as a number.
 */
function plainNumber(value: string, places = 0): string | null {
  const parts = written.exec(value)
  if (parts === null) return null

  const [, sign, before, after = '', exponent = '0'] = parts
  const digits = before + after
  const point = before.length + Number(exponent) + places
  const whole = (point <= 0 ? '' : digits.slice(0, point).padEnd(point, '0')).replace(/^0+(?=\d)/, '') || '0'
  const fraction = (point < 0 ? '0'.repeat(-point) + digits : digits.slice(Math.max(point, 0))).replace(/0+$/, '')
  const text = fraction === '' ? whole : `${whole}.${fraction}`
  return sign === '-' && /[1-9]/.test(text) ? `-${text}` : text
}

/**
 * A number as text, shown with the digits it has. Where the browser cannot format text digit
 * for digit, a number it holds exactly is formatted as a number, and any other is shown
 * plainly, as it is written, without the marks of the language: never rounded.
 */
function numberText(value: string, as: Intl.NumberFormat, isShare: boolean): string {
  const plain = plainNumber(value)
  if (plain === null) return value
  if (formatsDigits) return as.format(value as `${number}`)

  const number = Number(value)
  if (String(number) === plain) return as.format(number)
  return isShare ? `${plainNumber(value, 2)}%` : plain
}

/**
 * A value as a report shows it, or null for no value, which is shown as such and never as
 * zero. A number comes as text so that no digit is lost on the way, and is shown from that
 * text: every digit it has, up to the places its format shows.
 */
export function valueText(value: ReportValue | undefined, kind: ValueKind | null, format: ReportFormat | undefined): string | null {
  if (value === null || value === undefined) return null
  if (typeof value === 'boolean') return value ? 'Yes' : 'No'
  if (!isNumber(kind)) return String(value)
  if (format === 'percent') return numberText(String(value), percent, true)
  return numberText(String(value), kind === 'integer' || format === 'integer' ? whole : decimal, false)
}
