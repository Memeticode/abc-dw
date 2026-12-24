import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router'
import type { Reference } from '../../api/references'
import { getReferenceGraph, transformationKeys } from '../../api/transformations'
import { ErrorNote, Loading } from '../../components/Feedback'
import { Section } from '../../components/Section'
import { useGraphLayout } from '../../components/useGraphLayout'
import { builtOn } from '../dataSources/builtOn'
import { DependencyGraph } from '../dataTransformation/DependencyGraph'
import { GraphLayoutChoice } from '../dataTransformation/GraphLayoutChoice'
import { dependenciesPathOf } from '../dataTransformation/paths'

/**
 * What depends on a reference: the transformations whose SQL reads its table or the table
 * that records its changes, or whose foreign key refers to it, and those built on them, drawn
 * as a graph and then listed. A transformation leads to its own dependencies, so a chain can
 * be walked on from here a step at a time.
 */
export function ReferenceDependencies({ reference }: { reference: Reference }) {
  const graph = useQuery({
    queryKey: transformationKeys.referenceGraph(reference.id),
    queryFn: () => getReferenceGraph(reference.id),
  })
  const [layout, chooseLayout] = useGraphLayout('transformation-graph')

  if (graph.isPending) {
    return (
      <div className="tab-content scroll">
        <Loading label="Reading what depends on the reference…" />
      </div>
    )
  }

  if (graph.isError) {
    return (
      <div className="tab-content scroll">
        <ErrorNote error={graph.error} onRetry={() => graph.refetch()} />
      </div>
    )
  }

  // The reference is in the graph as its table and, when that is read, the table of its changes.
  const table = { schema: 'reference', name: reference.id }
  const own = graph.data.nodes.filter((node) => node.kind === 'Reference').map((node) => node.relation)
  const { reading, beyond } = builtOn(graph.data, ...own)

  if (reading.length === 0) {
    return (
      <div className="tab-content scroll">
        <p className="muted">
          No transformation depends on this reference. Once the SQL of one names{' '}
          <span className="mono">reference.{reference.id}</span>, or a foreign key of one refers to it, it is shown
          here.
        </p>
      </div>
    )
  }

  return (
    <div className="tab-content scroll">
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
          of={table}
          layout={layout}
          label={`What is built on reference ${reference.id}`}
        />
      </Section>

      <div className="two-lists">
        <div>
          <h3>Depended on by</h3>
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
