import type { IndexColumn } from '../../api/references'

/** What an index is ordered by, as it is said on the page: an index has no other name here. */
export const orderedBy = (columns: IndexColumn[]) =>
  columns.map((column) => (column.isDescending ? `${column.name} descending` : column.name)).join(', ')
