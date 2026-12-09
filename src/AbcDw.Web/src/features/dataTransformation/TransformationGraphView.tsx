import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { getWholeGraph, isUnderWay, listTransformations, transformationKeys } from '../../api/transformations'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { DependencyGraph, type GraphLayout } from './DependencyGraph'
import { pathOf, readPath } from './paths'

/** Where the browser keeps which way the graph was last laid out, so it is laid out that way the next time. */
const layoutKey = 'abcdw.transformation-graph.layout'

const layouts: { id: GraphLayout; label: string; title: string }[] = [
  { id: 'horizontal', label: 'Horizontal', title: 'What something reads stands to its left' },
  { id: 'vertical', label: 'Vertical', title: 'What something reads stands above it' },
]

/** The layout the browser remembers, or across when it remembers none or may not be asked. */
function rememberedLayout(): GraphLayout {
  try {
    return window.localStorage.getItem(layoutKey) === 'vertical' ? 'vertical' : 'horizontal'
  } catch {
    return 'horizontal'
  }
}

/**
 * Every transformation with what it reads, drawn, each saying how its last refresh went. It
 * keeps up with a run that is going on, as the list of transformations does.
 */
export function TransformationGraphView() {
  const transformations = useQuery({
    queryKey: transformationKeys.all,
    queryFn: listTransformations,
    refetchInterval: (query) =>
      query.state.data?.some((each) => each.latestExecution && isUnderWay(each.latestExecution.status)) ? 2000 : false,
  })
  const registered = (transformations.data ?? []).map((each) => `${each.id}/${each.revision}`).join(' ')
  const graph = useQuery({
    queryKey: transformationKeys.wholeGraph(registered),
    queryFn: getWholeGraph,
    enabled: transformations.isSuccess && transformations.data.length > 0,
  })
  const [layout, setLayout] = useState<GraphLayout>(rememberedLayout)
  const choose = (chosen: GraphLayout) => {
    setLayout(chosen)
    try {
      window.localStorage.setItem(layoutKey, chosen)
    } catch {
      // A browser that keeps nothing still lays the graph out as asked, until the page is left.
    }
  }
  const statuses = new Map((transformations.data ?? []).map((each) => [each.id, each.latestExecution?.status ?? null]))

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <div className="detail-title">
            <h2>Graph</h2>
          </div>
          <p className="muted">
            Every transformation with what it reads. An arrow points from what is read to what reads it. Each
            transformation says how its last refresh went, and leads to its page.
          </p>
        </div>
        <div className="choice" role="group" aria-label="Layout of the graph">
          {layouts.map((each) => (
            <button
              key={each.id}
              type="button"
              title={each.title}
              aria-pressed={layout === each.id}
              onClick={() => choose(each.id)}
            >
              {each.label}
            </button>
          ))}
        </div>
      </header>

      {transformations.isError || graph.isError ? (
        <div className="pad">
          <ErrorNote
            error={transformations.error ?? graph.error}
            onRetry={() => void (transformations.isError ? transformations.refetch() : graph.refetch())}
          />
        </div>
      ) : transformations.isSuccess && transformations.data.length === 0 ? (
        <EmptyState title="There is nothing to draw yet">
          The graph shows the transformations and what they read, once there are some.
        </EmptyState>
      ) : graph.data === undefined ? (
        <Loading label="Reading the graph…" />
      ) : (
        <div className="detail-body">
          <DependencyGraph
            graph={graph.data}
            label="Every transformation, what it reads, and how its last refresh went"
            layout={layout}
            statusOf={(id) => statuses.get(id) ?? null}
            pathOf={(node) => (node.kind === 'Transformation' ? pathOf(node.id) : readPath(node))}
          />
        </div>
      )}
    </div>
  )
}
