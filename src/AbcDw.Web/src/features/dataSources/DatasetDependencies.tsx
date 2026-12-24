import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router'
import { relationText, type Dataset } from '../../api/dataSources'
import { getDatasetGraph, transformationKeys } from '../../api/transformations'
import { ErrorNote, Loading } from '../../components/Feedback'
import { Section } from '../../components/Section'
import { useGraphLayout } from '../../components/useGraphLayout'
import { builtOn } from './builtOn'
import { DependencyGraph } from '../dataTransformation/DependencyGraph'
import { GraphLayoutChoice } from '../dataTransformation/GraphLayoutChoice'
import { dependenciesPathOf } from '../dataTransformation/paths'

/**
 * What depends on a dataset: the transformations whose SQL reads it, and those built on them,
 * drawn as a graph and then listed. A dataset depends on nothing that is registered, so there
 * is only what is built on it. A transformation leads to its own dependencies, so a chain can
 * be walked on from here a step at a time.
 */
export function DatasetDependencies({ dataset }: { dataset: Dataset }) {
  const graph = useQuery({
    queryKey: transformationKeys.datasetGraph(dataset.sourceId, dataset.id),
    queryFn: () => getDatasetGraph(dataset.sourceId, dataset.id),
  })
  const [layout, chooseLayout] = useGraphLayout('transformation-graph')

  if (graph.isPending) {
    return (
      <div className="detail-body">
        <Loading label="Reading what depends on the dataset…" />
      </div>
    )
  }

  if (graph.isError) {
    return (
      <div className="detail-body">
        <ErrorNote error={graph.error} onRetry={() => graph.refetch()} />
      </div>
    )
  }

  // Those whose own SQL reads the dataset, apart from those that are reached through them.
  const view = relationText(dataset.relation)
  const { reading, beyond } = builtOn(graph.data, dataset.relation)

  if (reading.length === 0) {
    return (
      <div className="detail-body">
        <p className="muted">
          No transformation reads this dataset. Once the SQL of one names <span className="mono">{view}</span>, it is
          shown here.
        </p>
      </div>
    )
  }

  return (
    <div className="detail-body">
      <Section title="Graph">
        <div className="graph-bar">
          <p className="field-hint">
            An arrow points from what is read, or referred to by a foreign key, to what reads it or refers to it. A
            box leads to what it stands for.
          </p>
          <GraphLayoutChoice layout={layout} onChoose={chooseLayout} />
        </div>
        <DependencyGraph
          graph={graph.data}
          of={dataset.relation}
          layout={layout}
          label={`What is built on dataset ${dataset.id} of source ${dataset.sourceId}`}
        />
      </Section>

      <div className="two-lists">
        <div>
          <h3>Read by</h3>
          <ul>
            {reading.map((node) => (
              <li key={node.id}>
                Transformation{' '}
                <Link className="mono" to={dependenciesPathOf(node.id)}>
                  {node.id}
                </Link>
              </li>
            ))}
          </ul>
        </div>
        <div>
          <h3>Built on those</h3>
          {beyond.length === 0 ? (
            <p className="muted">No other transformation.</p>
          ) : (
            <ul>
              {beyond.map((node) => (
                <li key={node.id}>
                  Transformation{' '}
                  <Link className="mono" to={dependenciesPathOf(node.id)}>
                    {node.id}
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
