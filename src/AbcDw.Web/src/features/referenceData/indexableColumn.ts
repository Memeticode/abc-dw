import { isShape } from '../../api/dataKinds'
import type { Column } from '../../api/references'

/** The most characters a text column can hold and still be one an index is ordered by, or one that is kept unique. */
export const maxIndexedLength = 450

/** What a form needs to know of a column to tell whether an index can be ordered by it. */
export type IndexableColumn = Pick<Column, 'name' | 'dataKind'> & { maxLength?: number | null }

/**
 * Why an index cannot be ordered by a column, in a few words, or null when it can. The same
 * holds for a column that is to be kept unique. The server decides: this only keeps a column
 * that it would refuse from being picked.
 */
export function whyNotIndexed(column: IndexableColumn): string | null {
  if (column.dataKind === 'JSON') {
    return 'JSON has no order'
  }

  if (column.dataKind === 'Binary') {
    return 'binary values have no max length'
  }

  if (isShape(column.dataKind)) {
    return 'shapes have no order'
  }

  if (column.dataKind === 'String' && column.maxLength == null) {
    return 'text of any length'
  }

  return column.dataKind === 'String' && column.maxLength != null && column.maxLength > maxIndexedLength
    ? `more than ${maxIndexedLength} characters`
    : null
}
