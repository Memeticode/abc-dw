import { useState } from 'react'
import type { ReportDefinition, ReportElement, ReportSource, ReportValues } from '../../api/reports'
import { ReportMetric } from './ReportMetric'
import { ReportParameters } from './ReportParameters'
import { ReportTable } from './ReportTable'
import { parametersOf, sameValue, valuesOf as valuesOfQuery, type ParameterValue } from './values'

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
 * a parameter narrows is read again from the top when that parameter is set, changed, or
 * cleared, with nothing open. An element it does not narrow stays as it is.
 *
 * What is set stays when the definition that is shown changes under it, as when a definition
 * that is being written is looked at again: it goes on narrowing whatever the parameter of
 * that ID is bound to now, as long as there is one of the same kind.
 */
export function ReportElements({ definition, source, sourceKey }: { definition: ReportDefinition; source: ReportSource; sourceKey: string }) {
  const parameters = parametersOf(definition)
  const [applied, setApplied] = useState<ReportValues>({})
  const valuesOf: ValuesOf = (query) => valuesOfQuery(parameters, applied, query)

  // What is set is changed from what it is at that moment, and stays the very same when nothing changes, so that nothing is read again for it.
  const apply = (parameter: string, value: ParameterValue | undefined) =>
    setApplied((current) => {
      const { [parameter]: was, ...others } = current
      if (value === undefined) return was === undefined ? current : others
      return sameValue(value, was) ? current : { ...others, [parameter]: value }
    })

  return (
    <div className="report">
      {parameters.length > 0 && (
        <ReportParameters parameters={parameters} applied={applied} onApply={apply} source={source} sourceKey={sourceKey} />
      )}
      <Element element={definition.root} source={source} sourceKey={sourceKey} valuesOf={valuesOf} />
    </div>
  )
}
