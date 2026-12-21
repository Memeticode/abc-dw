// The kinds of value a column can hold, as the API names them. They are the same on every engine.

/** The kinds a column of a reference can be given, in the order a form offers them. */
export const dataKinds = [
  'String',
  'Int32',
  'Int64',
  'Decimal',
  'Boolean',
  'Date',
  'DateTime',
  'DateTimeOffset',
  'Time',
  'Int16',
  'Float32',
  'Float64',
  'Uuid',
  'Binary',
  'JSON',
] as const

/**
 * The kinds of shapes: one on the earth and one on a flat plane. A dataset and a transformation
 * can hold them. A reference cannot yet, so no form offers them.
 */
export const shapeKinds = ['Geography', 'Geometry'] as const

/** The kind of value a column holds. */
export type DataKind = (typeof dataKinds)[number] | (typeof shapeKinds)[number]

/** Whether values of the kind are shapes, which are kept and shown and neither compared nor sorted. */
export const isShape = (kind: DataKind) => kind === 'Geography' || kind === 'Geometry'

/** A kind with its size, such as `String(20)` or `Decimal(10, 2)`. */
export function kindAndSize(
  dataKind: DataKind,
  maxLength: number | null,
  precision: number | null,
  scale: number | null,
): string {
  if (dataKind === 'String' && maxLength !== null) {
    return `String(${maxLength})`
  }

  return dataKind === 'Decimal' && precision !== null ? `Decimal(${precision}, ${scale})` : dataKind
}
