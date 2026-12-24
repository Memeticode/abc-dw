import type { DatasetName, SemanticValue } from '../../api/semantic'
import type { TransformationReadable } from '../../api/transformations'

// What the views and the forms of a mapping share: how a dataset is written and found among
// what can be read, which column a field is likely kept in, and how a value of the data is shown.

/** A dataset as it is written: its schema and its name with a dot between them. */
export const datasetText = (dataset: DatasetName) => `${dataset.schema}.${dataset.name}`

/** What can be read, as the forms of a mapping offer it: a table or view with its columns. */
export interface Readable {
  /** The dataset as `datasetText` writes it, which is what a form holds while one is chosen. */
  key: string
  dataset: DatasetName
  /** What it is, for the heading it is offered under. */
  group: string
  label: string
  columns: { name: string; dataKind: string }[]
}

const groups: Record<TransformationReadable['kind'], string> = {
  Transformation: 'Tables of transformations',
  Reference: 'References',
  SourceDataset: 'Datasets of data sources',
}

/** Everything a mapping can read, from everything a transformation may read. */
export function readablesOf(readable: TransformationReadable[]): Readable[] {
  return readable.map((each) => ({
    key: datasetText(each.relation),
    dataset: each.relation,
    group: groups[each.kind],
    label: each.kind === 'SourceDataset' ? `${each.sourceId} · ${each.id}` : each.id,
    columns: each.columns.map((column) => ({ name: column.name, dataKind: column.dataKind })),
  }))
}

/**
 * The column a field is likely kept in: the one named as the field is, whether the words of
 * the name are joined by hyphens or by underscores, and whatever its capitals. Nothing when
 * no column is named so.
 */
export function likelyColumn(field: string, columns: { name: string }[]): string {
  const plain = (name: string) => name.toLowerCase().replace(/[-_]/g, '')
  return columns.find((column) => plain(column.name) === plain(field))?.name ?? ''
}

/** A value of the data as a cell shows it. */
export const valueText = (value: SemanticValue) => (typeof value === 'boolean' ? (value ? 'true' : 'false') : String(value))
