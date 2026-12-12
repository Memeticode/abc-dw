import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router'
import { relationText } from '../../api/dataSources'
import { getTransformationGraph, transformationKeys, type Transformation } from '../../api/transformations'
import { ErrorNote, Loading } from '../../components/Feedback'
import { useGraphLayout } from '../../components/useGraphLayout'
import { DependencyGraph } from './DependencyGraph'
import { GraphLayoutChoice } from './GraphLayoutChoice'
import { dependenciesPathOf, readPath } from './paths'

/**
 * What a transformation depends on and what depends on it: the chains drawn as a graph, then
 * the two lists of what is one step away. A transformation in a list leads to its own
 * dependencies, so a chain can be walked a step at a time.
 */
export function TransformationDependencies({ transformation }: { transformation: Transformation }) {
  const { id } = transformation
  const graph = useQuery({ queryKey: transformationKeys.graph(id), queryFn: () => getTransformationGraph(id) })
  const [layout, chooseLayout] = useGraphLayout('transformation-graph')

  // Transformations first, as they are the ones with dependencies of their own to go on to.
  const reads = [
    ...transformation.reads.filter((read) => read.kind === 'Transformation'),
    ...transformation.reads.filter((read) => read.kind !== 'Transformation'),
  ]

  return (
    <div className="detail-body">
      <details className="section" open>
        <summary>
          <h3>Graph</h3>
        </summary>
        {graph.isPending ? (
          <Loading label="Reading the graph…" />
        ) : graph.isError ? (
          <ErrorNote error={graph.error} onRetry={() => graph.refetch()} />
        ) : graph.data.nodes.length <= 1 ? (
          <p className="muted">It reads nothing that is registered, and no transformation reads it.</p>
        ) : (
          <>
            <div className="graph-bar">
              <p className="field-hint">
                An arrow points from what is read to what reads it. A box leads to what it stands for.
              </p>
              <GraphLayoutChoice layout={layout} onChoose={chooseLayout} />
            </div>
            <DependencyGraph
              graph={graph.data}
              transformationId={id}
              layout={layout}
              label={`What ${id} is built on and what is built on it`}
            />
          </>
        )}
      </details>

      <div className="two-lists">
        <div>
          <h3>Depends on</h3>
          {reads.length === 0 ? (
            <p className="muted">Nothing that is registered.</p>
          ) : (
            <ul>
              {reads.map((read) => (
                <li key={relationText(read.relation)}>
                  {read.kind === 'SourceDataset' ? 'Dataset' : read.kind}{' '}
                  <Link className="mono" to={readPath(read)}>
                    {read.kind === 'Transformation' ? read.id : relationText(read.relation)}
                  </Link>
                </li>
              ))}
            </ul>
          )}
        </div>
        <div>
          <h3>Depended on by</h3>
          {transformation.readBy.length === 0 ? (
            <p className="muted">No other transformation.</p>
          ) : (
            <ul>
              {transformation.readBy.map((reader) => (
                <li key={reader}>
                  Transformation{' '}
                  <Link className="mono" to={dependenciesPathOf(reader)}>
                    {reader}
                  </Link>
                </li>
              ))}
            </ul>
          )}
        </div>
      </div>
    </div>
  )
}
