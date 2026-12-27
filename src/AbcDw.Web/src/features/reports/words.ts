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

const whole = new Intl.NumberFormat(undefined, { maximumFractionDigits: 0 })
const decimal = new Intl.NumberFormat(undefined, { maximumFractionDigits: 10 })
const percent = new Intl.NumberFormat(undefined, { style: 'percent', maximumFractionDigits: 2 })

/**
 * A value as a report shows it, or null for no value, which is shown as such and never as
 * zero. A number comes as text so that no digit is lost on the way, and one too long to be
 * told exactly as a number here is shown as it came.
 */
export function valueText(value: ReportValue | undefined, kind: ValueKind | null, format: ReportFormat | undefined): string | null {
  if (value === null || value === undefined) return null
  if (typeof value === 'boolean') return value ? 'Yes' : 'No'
  if (!isNumber(kind)) return String(value)

  const number = Number(value)
  if (!Number.isFinite(number)) return String(value)
  if (format === 'percent') return percent.format(number)
  if (kind === 'integer' || format === 'integer') {
    return Number.isSafeInteger(number) ? whole.format(number) : String(value)
  }

  return decimal.format(number)
}
