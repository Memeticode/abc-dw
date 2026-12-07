// The kinds of value a column can hold, as the API names them. They are the same on every engine.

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

/** The kind of value a column holds. */
export type DataKind = (typeof dataKinds)[number]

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
