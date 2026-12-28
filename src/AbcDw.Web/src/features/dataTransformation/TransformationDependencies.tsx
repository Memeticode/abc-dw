import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router'
import { relationText } from '../../api/dataSources'
import {
  getTransformationGraph,
  listTransformations,
  transformationKeys,
  type Transformation,
  type TransformationRead,
} from '../../api/transformations'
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
  // The tags of every transformation, which the list beside this reads too: each box of the graph has its own under its name.
  const transformations = useQuery({ queryKey: transformationKeys.all, queryFn: listTransformations })
  const tags = new Map((transformations.data ?? []).map((each) => [each.id, each.tags]))

  // What its foreign keys refer to, it depends on as on what it reads.
  const referredTo: TransformationRead[] = transformation.constraints
    .flatMap((constraint) => (constraint.target === null ? [] : [constraint.target]))
    .filter((target) => !transformation.reads.some((read) => read.kind === target.kind && read.id === target.id))
    .map((target) => ({ kind: target.kind, id: target.id, sourceId: null, relation: target.table }))
    .filter((read, at, all) => all.findIndex((other) => other.kind === read.kind && other.id === read.id) === at)

  // Transformations first, as they are the ones with dependencies of their own to go on to.
  const all = [...transformation.reads, ...referredTo]
  const reads = [...all.filter((read) => read.kind === 'Transformation'), ...all.filter((read) => read.kind !== 'Transformation')]
  const isReferredTo = (read: TransformationRead) => referredTo.includes(read)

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
                An arrow points from what is read, or referred to by a foreign key, to what reads it or refers to it. A
                box leads to what it stands for, and a transformation has its tags under its name.
              </p>
              <GraphLayoutChoice layout={layout} onChoose={chooseLayout} />
            </div>
            <DependencyGraph
              graph={graph.data}
              of={transformation.table}
              layout={layout}
              label={`What ${id} is built on and what is built on it`}
              tagsOf={(transformationId) => tags.get(transformationId) ?? []}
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
                  {isReferredTo(read) && <span className="muted"> (referred to by a foreign key)</span>}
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
