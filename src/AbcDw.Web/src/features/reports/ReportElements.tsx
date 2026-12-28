import { useState } from 'react'
import type {
  DateRange,
  DateRangeParameter,
  ReportDefinition,
  ReportElement,
  ReportSource,
  ReportValues,
} from '../../api/reports'
import { ReportMetric } from './ReportMetric'
import { ReportParameters } from './ReportParameters'
import { ReportTable } from './ReportTable'

/** What is set of the parameters that narrow a query, or undefined when nothing is. */
type ValuesOf = (query: string) => ReportValues | undefined

function Element({
  element,
  source,
  sourceKey,
  valuesOf,
}: {
  element: ReportElement
  source: ReportSource
  sourceKey: string
  valuesOf: ValuesOf
}) {
  switch (element.kind) {
    case 'flow':
      return (
        <div className="report-flow">
          {element.children.map((child) => (
            <Element key={child.id} element={child} source={source} sourceKey={sourceKey} valuesOf={valuesOf} />
          ))}
        </div>
      )
    case 'metric': {
      // An element whose query is narrowed starts anew when what is set changes: nothing read before stays under it.
      const values = valuesOf(element.query)
      return <ReportMetric key={JSON.stringify(values ?? null)} element={element} source={source} sourceKey={sourceKey} values={values} />
    }
    case 'table': {
      const values = valuesOf(element.query)
      return <ReportTable key={JSON.stringify(values ?? null)} element={element} source={source} sourceKey={sourceKey} values={values} />
    }
  }
}

/** The periods a report declares, as far as what is written can be shown: a definition that is looked at before it is checked may say anything. */
function periodsOf(definition: ReportDefinition): DateRangeParameter[] {
  const declared: unknown = definition.parameters
  return Array.isArray(declared)
    ? declared.filter(
        (each): each is DateRangeParameter =>
          typeof each === 'object' &&
          each !== null &&
          each.kind === 'dateRange' &&
          typeof each.id === 'string' &&
          typeof each.label === 'string' &&
          Array.isArray(each.bindings),
      )
    : []
}

/**
 * A report as it is shown: what a reader may set of it first, then its elements in the order
 * it gives them, each reading its own rows, so that one that cannot be read says so in its
 * place and the others are shown.
 *
 * `source` says where the rows are read from, a kept report or a definition that is not
 * saved, and `sourceKey` tells one such source from another: rows that were read for one are
 * not shown for another.
 *
 * What a reader sets is kept here and nowhere else: it is sent with each page that is read,
 * and is no part of the report. Each showing of a report has its own. An element whose query
 * the period narrows is read again from the top when the period is set or cleared, with
 * nothing open. An element the period does not narrow stays as it is.
 */
export function ReportElements({ definition, source, sourceKey }: { definition: ReportDefinition; source: ReportSource; sourceKey: string }) {
  const periods = periodsOf(definition)
  const [applied, setApplied] = useState<ReportValues>({})

  const valuesOf: ValuesOf = (query) => {
    const narrowing = periods.filter(
      (period) => applied[period.id] !== undefined && period.bindings.some((binding) => binding?.query === query),
    )
    return narrowing.length === 0 ? undefined : Object.fromEntries(narrowing.map((period) => [period.id, applied[period.id]]))
  }

  // What is set is changed from what it is at that moment, and stays the very same when nothing changes, so that nothing is read again for it.
  const apply = (parameter: string, range: DateRange | undefined) =>
    setApplied((current) => {
      const { [parameter]: was, ...others } = current
      if (range === undefined) return was === undefined ? current : others
      return range.from === was?.from && range.through === was?.through ? current : { ...others, [parameter]: range }
    })

  return (
    <div className="report">
      {periods.length > 0 && <ReportParameters periods={periods} applied={applied} onApply={apply} />}
      <Element element={definition.root} source={source} sourceKey={sourceKey} valuesOf={valuesOf} />
    </div>
  )
}
