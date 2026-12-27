import type { ReportDefinition, ReportElement, ReportSource } from '../../api/reports'
import { ReportMetric } from './ReportMetric'
import { ReportTable } from './ReportTable'

function Element({ element, source, sourceKey }: { element: ReportElement; source: ReportSource; sourceKey: string }) {
  switch (element.kind) {
    case 'flow':
      return (
        <div className="report-flow">
          {element.children.map((child) => (
            <Element key={child.id} element={child} source={source} sourceKey={sourceKey} />
          ))}
        </div>
      )
    case 'metric':
      return <ReportMetric element={element} source={source} sourceKey={sourceKey} />
    case 'table':
      return <ReportTable element={element} source={source} sourceKey={sourceKey} />
  }
}

/**
 * A report as it is shown: its elements in the order it gives them, each reading its own
 * rows, so that one that cannot be read says so in its place and the others are shown.
 *
 * `source` says where the rows are read from, a kept report or a definition that is not
 * saved, and `sourceKey` tells one such source from another: rows that were read for one are
 * not shown for another.
 */
export function ReportElements({ definition, source, sourceKey }: { definition: ReportDefinition; source: ReportSource; sourceKey: string }) {
  return (
    <div className="report">
      <Element element={definition.root} source={source} sourceKey={sourceKey} />
    </div>
  )
}
