import { useEffect, useState } from 'react'
import type { DateRange, DateRangeParameter, ReportParameter, ReportSource, ReportValues, SelectionKey } from '../../api/reports'
import { ReportSelection } from './ReportSelection'
import { fits, settle, type ParameterValue } from './values'
import { dayText } from './words'

/**
 * What two days that are picked come to: the period they are, nothing picked, days that are
 * still being picked, or days that are no period, with why.
 */
function read(from: string, through: string): { range: DateRange } | { range: null } | { unfinished: true } | { wrong: string } {
  if (from === '' && through === '') return { range: null }
  if (from === '' || through === '') return { unfinished: true }

  // A year is typed a digit at a time, and is a year of its own after each: 2, 20, 202. Such a day is still being written.
  const written = /^[1-9]\d{3}-\d{2}-\d{2}$/
  if (!written.test(from) || !written.test(through)) return { unfinished: true }
  return through < from ? { wrong: 'The period ends before it starts.' } : { range: { from, through } }
}

/**
 * One period of a report, on one line: its two days, which narrow the report by themselves
 * once both are picked and are a period, and a way to clear them.
 *
 * The days as they are being picked and the period that is applied are two things. Days that
 * are no period yet, or are none, narrow nothing: what was applied stays applied, and the
 * line under the days says so, and what is shown.
 */
function Period({
  period,
  applied,
  onApply,
}: {
  period: DateRangeParameter
  applied: DateRange | undefined
  onApply: (range: DateRange | undefined) => void
}) {
  const [from, setFrom] = useState(applied?.from ?? '')
  const [through, setThrough] = useState(applied?.through ?? '')
  const picked = read(from, through)
  const isApplied =
    'range' in picked && (picked.range === null ? applied === undefined : picked.range.from === applied?.from && picked.range.through === applied?.through)

  // What is picked is applied once it has been left alone for a moment, when it is a period or nothing at all.
  useEffect(() => {
    const now = read(from, through)
    if (!('range' in now)) return
    const range = now.range ?? undefined
    const settled = window.setTimeout(() => onApply(range), settle)
    return () => window.clearTimeout(settled)
    // oxlint-disable-next-line react-hooks/exhaustive-deps -- only what is picked starts the wait: applying it does the same whenever it is done
  }, [from, through])

  const clear = () => {
    setFrom('')
    setThrough('')
    onApply(undefined)
  }

  const shown =
    applied === undefined
      ? 'Every day is shown.'
      : applied.from === applied.through
        ? `${dayText(applied.from)} is shown.`
        : `${dayText(applied.from)} to ${dayText(applied.through)} is shown.`

  return (
    <div className="report-period" role="group" aria-label={period.label}>
      <span className="report-period-label">{period.label}</span>
      <input type="date" aria-label="From" max="9999-12-31" value={from} onChange={(event) => setFrom(event.target.value)} />
      <span className="muted" aria-hidden="true">
        to
      </span>
      <input type="date" aria-label="Through" max="9999-12-31" value={through} onChange={(event) => setThrough(event.target.value)} />
      {(from !== '' || through !== '' || applied !== undefined) && (
        <button type="button" className="button small" onClick={clear}>
          Clear
        </button>
      )}
      {'wrong' in picked ? (
        <p className="report-period-note wrong" role="alert">
          {picked.wrong} {shown}
        </p>
      ) : (
        !isApplied &&
        'unfinished' in picked && (
          <p className="report-period-note muted" role="status">
            Pick both days to narrow the report. {shown}
          </p>
        )
      )}
    </div>
  )
}

/**
 * What a reader may set of a report, above what the report shows: a control for each
 * parameter the report declares, a period or a selection, side by side. Setting one changes
 * nothing that is kept: the report and its history stay as they are, and what is set is
 * sent with each page that is read.
 */
export function ReportParameters({
  parameters,
  applied,
  onApply,
  source,
  sourceKey,
}: {
  parameters: ReportParameter[]
  applied: ReportValues
  /** Sets one parameter, or clears it. */
  onApply: (parameter: string, value: ParameterValue | undefined) => void
  /** Where the report is read from, which is where what can be chosen is asked too. */
  source: ReportSource
  sourceKey: string
}) {
  return (
    <div className="report-parameters">
      {parameters.map((parameter) => {
        // What is set is shown in a control of its kind: what was set for another kind of parameter under the same ID is not.
        const set = fits(parameter, applied[parameter.id]) ? applied[parameter.id] : undefined
        return parameter.kind === 'selection' ? (
          <ReportSelection
            key={`selection ${parameter.id}`}
            selection={parameter}
            applied={set as SelectionKey[] | undefined}
            onApply={(keys) => onApply(parameter.id, keys)}
            source={source}
            sourceKey={sourceKey}
          />
        ) : (
          <Period
            key={`period ${parameter.id}`}
            period={parameter}
            applied={set as DateRange | undefined}
            onApply={(range) => onApply(parameter.id, range)}
          />
        )
      })}
    </div>
  )
}
