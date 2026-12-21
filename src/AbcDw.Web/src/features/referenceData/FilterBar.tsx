import { useState, type FormEvent } from 'react'
import type { DataKind } from '../../api/dataKinds'
import { takesValue, type Filter, type FilterOperator } from '../../api/references'
import { CloseIcon, PlusIcon } from '../../components/icons'
import { isNumeric } from './values'

const operatorLabels: Record<FilterOperator, string> = {
  Contains: 'contains',
  StartsWith: 'starts with',
  Equal: 'is',
  NotEqual: 'is not',
  LessThan: 'is less than',
  LessThanOrEqual: 'is at most',
  GreaterThan: 'is greater than',
  GreaterThanOrEqual: 'is at least',
  IsNull: 'is null',
  IsNotNull: 'is not null',
}

/** The operators that can be used on a column of a kind, the most useful one first. */
function operatorsFor(kind: DataKind): FilterOperator[] {
  switch (kind) {
    case 'String':
      return ['Contains', 'StartsWith', 'Equal', 'NotEqual', 'IsNull', 'IsNotNull']
    case 'JSON':
    case 'Binary':
    case 'Geography':
    case 'Geometry':
      return ['IsNull', 'IsNotNull']
    case 'Boolean':
    case 'Uuid':
      return ['Equal', 'NotEqual', 'IsNull', 'IsNotNull']
    default:
      return [
        'Equal',
        'NotEqual',
        'LessThan',
        'LessThanOrEqual',
        'GreaterThan',
        'GreaterThanOrEqual',
        'IsNull',
        'IsNotNull',
      ]
  }
}

/** A column that rows can be filtered by: its name, and the kind of value it holds, which says how it can be compared. */
export interface FilterColumn {
  name: string
  dataKind: DataKind
}

interface FilterBarProps {
  /** The columns of what the rows are of: a reference, a dataset, or a transformation. */
  columns: FilterColumn[]
  filters: Filter[]
  onChange: (filters: Filter[]) => void
}

/** Builds the conditions a row must meet to be shown, and lists the ones in force. */
export function FilterBar({ columns, filters, onChange }: FilterBarProps) {
  const [columnName, setColumnName] = useState(columns[0]?.name ?? '')
  const [operator, setOperator] = useState<FilterOperator>(operatorsFor(columns[0]?.dataKind ?? 'String')[0])
  const [value, setValue] = useState('')

  const column = columns.find((candidate) => candidate.name === columnName) ?? columns[0]
  if (!column) {
    return null
  }

  const operators = operatorsFor(column.dataKind)
  const needsValue = takesValue(operator)

  const chooseColumn = (name: string) => {
    const chosen = columns.find((candidate) => candidate.name === name) ?? column
    setColumnName(chosen.name)
    // Keep the operator when the new column can use it too.
    const allowed = operatorsFor(chosen.dataKind)
    setOperator(allowed.includes(operator) ? operator : allowed[0])
  }

  const add = (event: FormEvent) => {
    event.preventDefault()
    if (needsValue && value === '') {
      return
    }

    onChange([...filters, { column: column.name, operator, value: needsValue ? value : '' }])
    setValue('')
  }

  return (
    <div className="filter-bar">
      <form className="filter-form" onSubmit={add} aria-label="Add a filter">
        <select aria-label="Column to filter on" value={column.name} onChange={(event) => chooseColumn(event.target.value)}>
          {columns.map((candidate) => (
            <option key={candidate.name} value={candidate.name}>
              {candidate.name}
            </option>
          ))}
        </select>
        <select
          aria-label="How to compare"
          value={operator}
          onChange={(event) => setOperator(event.target.value as FilterOperator)}
        >
          {operators.map((candidate) => (
            <option key={candidate} value={candidate}>
              {operatorLabels[candidate]}
            </option>
          ))}
        </select>
        {needsValue && (
          <input
            type={column.dataKind === 'Date' ? 'date' : 'text'}
            aria-label="Value to compare with"
            placeholder="Value"
            inputMode={isNumeric(column.dataKind) ? 'decimal' : undefined}
            value={value}
            onChange={(event) => setValue(event.target.value)}
          />
        )}
        <button type="submit" className="button" disabled={needsValue && value === ''}>
          <PlusIcon />
          Filter
        </button>
      </form>

      {filters.length > 0 && (
        <ul className="chips" aria-label="Filters in force">
          {filters.map((filter, index) => (
            <li key={index} className="chip">
              <span>
                <strong>{filter.column}</strong> {operatorLabels[filter.operator]}
                {takesValue(filter.operator) && <> “{filter.value}”</>}
              </span>
              <button
                type="button"
                aria-label={`Remove the filter on ${filter.column}`}
                onClick={() => onChange(filters.filter((_, other) => other !== index))}
              >
                <CloseIcon />
              </button>
            </li>
          ))}
          {filters.length > 1 && (
            <li>
              <button type="button" className="link-button" onClick={() => onChange([])}>
                Clear all
              </button>
            </li>
          )}
        </ul>
      )}
    </div>
  )
}
