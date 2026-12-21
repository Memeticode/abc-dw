import { isShape, type DataKind } from '../../api/dataKinds'
import type { CheckCondition, Column, Comparison } from '../../api/references'

/** What a check can ask of a column, as the form for adding one offers it. */
export type Ask = Comparison | 'Between' | 'OneOf' | 'NotBlank' | 'MinLength' | 'Like' | 'CompareColumns'

export const comparisons: Comparison[] = [
  'Equal',
  'NotEqual',
  'LessThan',
  'LessThanOrEqual',
  'GreaterThan',
  'GreaterThanOrEqual',
]

/** How a comparison is said, between the name of the column and what it compares to. */
export const comparisonWords: Record<Comparison, string> = {
  Equal: 'is',
  NotEqual: 'is not',
  LessThan: 'is less than',
  LessThanOrEqual: 'is at most',
  GreaterThan: 'is more than',
  GreaterThanOrEqual: 'is at least',
}

export const askWords: Record<Ask, string> = {
  ...comparisonWords,
  Between: 'is from … to …',
  OneOf: 'is one of',
  NotBlank: 'is not blank',
  MinLength: 'has at least … characters',
  Like: 'matches a pattern',
  CompareColumns: 'compares to another column',
}

const numbers: DataKind[] = ['Int16', 'Int32', 'Int64', 'Float32', 'Float64', 'Decimal']

/** Whether a check can be about a column of a kind at all: JSON, binary values, and shapes cannot be compared. */
export const canBeChecked = (kind: DataKind) => kind !== 'JSON' && kind !== 'Binary' && !isShape(kind)

/** Whether values of a kind have an order, so that one can be smaller than another. */
const isOrdered = (kind: DataKind) => canBeChecked(kind) && kind !== 'Boolean' && kind !== 'Uuid'

/** What a check can ask of a column of a kind, in the order the form offers it. */
export function asksFor(kind: DataKind): Ask[] {
  if (!canBeChecked(kind)) {
    return []
  }

  const asks: Ask[] = isOrdered(kind) ? [...comparisons, 'Between'] : ['Equal', 'NotEqual']
  if (kind !== 'Boolean') {
    asks.push('OneOf')
  }

  if (kind === 'String') {
    asks.push('NotBlank', 'MinLength', 'Like')
  }

  asks.push('CompareColumns')
  return asks
}

/** Whether a column of one kind can be compared to a column of another, by a comparison. */
export function canCompareColumns(one: DataKind, other: DataKind, comparison: Comparison): boolean {
  const sameKind = one === other || (numbers.includes(one) && numbers.includes(other))
  const ordered = comparison === 'Equal' || comparison === 'NotEqual' || (isOrdered(one) && isOrdered(other))
  return sameKind && canBeChecked(one) && canBeChecked(other) && ordered
}

/** How a value of a kind is written, as an example in an empty field. */
export const examples: Partial<Record<DataKind, string>> = {
  Int16: '0',
  Int32: '0',
  Int64: '0',
  Float32: '0.5',
  Float64: '0.5',
  Decimal: '0.00',
  Uuid: '0f8fad5b-d9cb-469f-a165-70867728950e',
  Date: '2026-03-31',
  Time: '13:45',
  DateTime: '2026-03-31T13:45:00',
  DateTimeOffset: '2026-03-31T13:45:00+00:00',
}

/**
 * A condition in words, such as `price is at least 0`, as the server says it: text in
 * quotes, other values as they are written.
 */
export function describeCondition(condition: CheckCondition, columns: Pick<Column, 'name' | 'dataKind'>[]): string {
  const kind = columns.find((column) => column.name === condition.column)?.dataKind
  const values = condition.values ?? []
  const value = (text: string) => (kind === 'String' ? `"${text}"` : text)
  const column = condition.column

  switch (condition.kind) {
    case 'Compare':
      return `${column} ${comparisonWords[condition.comparison ?? 'Equal']} ${value(values[0] ?? '')}`
    case 'Between':
      return `${column} is from ${value(values[0] ?? '')} to ${value(values[1] ?? '')}`
    case 'OneOf':
      return `${column} is one of ${values.map(value).join(', ')}`
    case 'NotBlank':
      return `${column} is not blank`
    case 'MinLength':
      return `${column} has at least ${condition.length === 1 ? '1 character' : `${condition.length} characters`}`
    case 'Like':
      return `${column} matches "${values[0] ?? ''}"`
    case 'CompareColumns':
      return `${column} ${comparisonWords[condition.comparison ?? 'Equal']} ${condition.otherColumn}`
  }
}
