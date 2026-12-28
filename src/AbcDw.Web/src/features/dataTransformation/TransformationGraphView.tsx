import { useQuery } from '@tanstack/react-query'
import { getWholeGraph, isSettling, listTransformations, transformationKeys } from '../../api/transformations'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { useGraphLayout } from '../../components/useGraphLayout'
import { DependencyGraph } from './DependencyGraph'
import { GraphLayoutChoice } from './GraphLayoutChoice'
import { pathOf, readPath } from './paths'

/**
 * Every transformation with what it reads, drawn, each saying how its last refresh went and
 * what its validations come to, with the tags it is marked with under its name. It keeps up with a run that is going on, and with the checks
 * that follow it, as the list of transformations does. This is what the feature opens on.
 */
export function TransformationGraphView() {
  const transformations = useQuery({
    queryKey: transformationKeys.all,
    queryFn: listTransformations,
    refetchInterval: (query) => (query.state.data?.some((each) => isSettling(each.latestExecution)) ? 2000 : false),
  })
  const registered = (transformations.data ?? []).map((each) => `${each.id}/${each.revision}`).join(' ')
  const graph = useQuery({
    queryKey: transformationKeys.wholeGraph(registered),
    queryFn: getWholeGraph,
    enabled: transformations.isSuccess && transformations.data.length > 0,
  })
  const [layout, chooseLayout] = useGraphLayout('transformation-graph')
  const statuses = new Map((transformations.data ?? []).map((each) => [each.id, each.latestExecution?.status ?? null]))
  const validations = new Map((transformations.data ?? []).map((each) => [each.id, each.validations]))
  const tags = new Map((transformations.data ?? []).map((each) => [each.id, each.tags]))

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <div className="detail-title">
            <h2>Graph</h2>
          </div>
          <p className="muted">
            Every transformation with what it reads. An arrow points from what is read to what reads it. Each
            transformation says how its last refresh went and, beside that, what its validations come to, has the
            tags it is marked with under its name, and leads to its page.
          </p>
        </div>
        <GraphLayoutChoice layout={layout} onChoose={chooseLayout} />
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
            label="Every transformation, what it reads, how its last refresh went, and what its validations come to"
            layout={layout}
            statusOf={(id) => statuses.get(id) ?? null}
            validationsOf={(id) => validations.get(id) ?? null}
            tagsOf={(id) => tags.get(id) ?? []}
            pathOf={(node) => (node.kind === 'Transformation' ? pathOf(node.id) : readPath(node))}
          />
        </div>
      )}
    </div>
  )
}
