import { useQuery } from '@tanstack/react-query'
import { Fragment } from 'react'
import { Link } from 'react-router'
import { relationText, type DataSource } from '../../api/dataSources'
import { getSourceGraph, transformationKeys, type TransformationRead } from '../../api/transformations'
import { ErrorNote, Loading } from '../../components/Feedback'
import { Section } from '../../components/Section'
import { useGraphLayout } from '../../components/useGraphLayout'
import { DependencyGraph } from '../dataTransformation/DependencyGraph'
import { GraphLayoutChoice } from '../dataTransformation/GraphLayoutChoice'
import { dependenciesPathOf } from '../dataTransformation/paths'
import { builtOn } from './builtOn'

/**
 * What depends on a source: the transformations that read its datasets, and those built on
 * them. The datasets that are read are drawn with what is built on them, and then every
 * dataset of the source is listed with the transformations that read it, so one that nothing
 * reads is seen too. A dataset and a transformation each lead to their own dependencies.
 */
export function SourceDependencies({ source }: { source: DataSource }) {
  const graph = useQuery({
    queryKey: transformationKeys.sourceGraph(source.id),
    queryFn: () => getSourceGraph(source.id),
  })
  const [layout, chooseLayout] = useGraphLayout('transformation-graph')
  const datasetPath = (id: string) =>
    `/data-sources/sources/${encodeURIComponent(source.id)}/datasets/${encodeURIComponent(id)}?tab=dependencies`

  if (source.datasets.length === 0) {
    return (
      <div className="detail-body">
        <p className="muted">The source has no datasets yet, so no transformation reads from it.</p>
      </div>
    )
  }

  if (graph.isPending) {
    return (
      <div className="detail-body">
        <Loading label="Reading what depends on the source…" />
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

  if (graph.data.nodes.length === 0) {
    return (
      <div className="detail-body">
        <p className="muted">
          No transformation reads a dataset of this source. Once the SQL of one names a dataset in schema{' '}
          <span className="mono">{source.schema}</span>, it is shown here.
        </p>
      </div>
    )
  }

  const links = (transformations: TransformationRead[]) =>
    transformations.map((node, at) => (
      <Fragment key={node.id}>
        {at > 0 && ', '}
        <Link className="mono" to={dependenciesPathOf(node.id)}>
          {node.id}
        </Link>
      </Fragment>
    ))

  return (
    <div className="detail-body">
      <Section title="Graph">
        <div className="graph-bar">
          <p className="field-hint">
            The datasets of the source that a transformation reads, with what is built on them. An arrow points from
            what is read, or referred to by a foreign key, to what reads it or refers to it. A box leads to the
            dependencies of what it stands for.
          </p>
          <GraphLayoutChoice layout={layout} onChoose={chooseLayout} />
        </div>
        <DependencyGraph
          graph={graph.data}
          layout={layout}
          label={`What is built on the datasets of source ${source.id}`}
          pathOf={(node) => (node.kind === 'SourceDataset' ? datasetPath(node.id) : dependenciesPathOf(node.id))}
        />
      </Section>

      <Section title="Datasets">
        <div className="panel">
          <table className="grid">
            <thead>
              <tr>
                <th scope="col">
                  <span className="th-label">Dataset</span>
                </th>
                <th scope="col">
                  <span className="th-label">Read by</span>
                </th>
                <th scope="col">
                  <span className="th-label">Built on those</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {source.datasets.map((dataset) => {
                const { reading, beyond } = builtOn(graph.data, dataset.relation)
                return (
                  <tr key={dataset.id}>
                    <td className="mono">
                      <Link to={datasetPath(dataset.id)} title={relationText(dataset.relation)}>
                        {dataset.id}
                      </Link>
                    </td>
                    <td>{reading.length === 0 ? <span className="muted">No transformation</span> : links(reading)}</td>
                    <td>{links(beyond)}</td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      </Section>
    </div>
  )
}
