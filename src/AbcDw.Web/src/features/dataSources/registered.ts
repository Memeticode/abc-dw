import type { Connection } from '../../api/connections'
import { relationText, type DataSourceSummary, type RelationName } from '../../api/dataSources'

// What is registered already, which cannot be registered again. The server decides; this keeps
// the pages from offering what it would refuse.

/**
 * The source that reads a database on the server of a connection, or undefined when none
 * does. It can be read through another connection to the same server.
 */
export function sourceReading(
  connection: Connection,
  database: string,
  sources: DataSourceSummary[],
  connections: Connection[],
): DataSourceSummary | undefined {
  const there = new Set(
    connections
      .filter(
        (other) =>
          other.id === connection.id ||
          (other.kind === connection.kind &&
            other.port === connection.port &&
            other.server.toLowerCase() === connection.server.toLowerCase()),
      )
      .map((other) => other.id),
  )
  return sources.find(
    (source) => source.connectionId !== null && there.has(source.connectionId) && source.database === database,
  )
}

/** What is needed of a source to tell which tables and views are registered. */
interface RegisteringSource {
  id: string
  connectionId: string | null
  datasets: { id: string; backingRelation: RelationName }[]
}

/** A dataset, and the source it belongs to. */
export interface RegisteredDataset {
  sourceId: string
  id: string
}

/**
 * The datasets that read each table or view a source could register, by the name of the
 * table or view. The sources that read this database share its tables and views, so for one
 * of them the datasets of the others count too.
 */
export function datasetsByRelation(
  source: RegisteringSource,
  sources: DataSourceSummary[],
): Map<string, RegisteredDataset[]> {
  const sharing: RegisteringSource[] =
    source.connectionId === null
      ? [source, ...sources.filter((other) => other.connectionId === null && other.id !== source.id)]
      : [source]
  const registered = new Map<string, RegisteredDataset[]>()
  for (const { id: sourceId, datasets } of sharing) {
    for (const dataset of datasets) {
      const relation = relationText(dataset.backingRelation)
      registered.set(relation, [...(registered.get(relation) ?? []), { sourceId, id: dataset.id }])
    }
  }

  return registered
}

/** A dataset as it is written on the page of a source: with its source when that is another one. */
export const datasetText = (dataset: RegisteredDataset, source: { id: string }) =>
  dataset.sourceId === source.id ? dataset.id : `${dataset.sourceId}.${dataset.id}`
