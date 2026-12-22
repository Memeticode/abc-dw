import type { DataKind } from '../../api/dataKinds'
import type { Column, Value } from '../../api/references'
import { displayText, isNumeric } from './values'

const placeholders: Partial<Record<DataKind, string>> = {
  Uuid: '00000000-0000-0000-0000-000000000000',
  Binary: 'Base64',
  DateTimeOffset: '2026-01-31T13:45:00+00:00',
  JSON: '{ }',
  Geography: 'POINT (4.47917 51.9225)',
  Geometry: 'POINT (155000 463000)',
}

interface ValueFieldProps {
  id: string
  column: Column
  /** The field's text. The empty field stands for null. */
  text: string
  onChange: (text: string) => void
  /** True for text that holds line breaks, which a one-line field would drop. */
  multiline?: boolean
  invalid?: boolean
}

/** The form field for one value of a row, of the kind that suits the column. */
export function ValueField({ id, column, text, onChange, multiline = false, invalid = false }: ValueFieldProps) {
  const shared = { id, value: text, 'aria-invalid': invalid || undefined }

  // The browser counts characters the way the server does, so it can stop at the column's limit.
  const maxLength = column.dataKind === 'String' ? (column.maxLength ?? undefined) : undefined

  // An empty field is null, so that is what an empty field of a column that allows it says.
  const placeholder = placeholders[column.dataKind] ?? (column.isNullable ? 'null' : undefined)

  switch (column.dataKind) {
    case 'Boolean':
      return (
        <select {...shared} onChange={(event) => onChange(event.target.value)}>
          <option value="">{column.isNullable ? 'null' : ''}</option>
          <option value="true">true</option>
          <option value="false">false</option>
        </select>
      )
    case 'Date':
      return <input {...shared} type="date" onChange={(event) => onChange(event.target.value)} />
    case 'DateTime':
      return <input {...shared} type="datetime-local" step="1" onChange={(event) => onChange(event.target.value)} />
    case 'Time':
      return <input {...shared} type="time" step="1" onChange={(event) => onChange(event.target.value)} />
    // A shape is typed as its well-known text, which for an area or a line runs over many points.
    case 'JSON':
    case 'Geography':
    case 'Geometry':
      return (
        <textarea
          {...shared}
          className="mono"
          rows={4}
          placeholder={placeholder}
          spellCheck={false}
          onChange={(event) => onChange(event.target.value)}
        />
      )
    default:
      return multiline ? (
        <textarea
          {...shared}
          rows={4}
          maxLength={maxLength}
          placeholder={placeholder}
          onChange={(event) => onChange(event.target.value)}
        />
      ) : (
        <input
          {...shared}
          type="text"
          maxLength={maxLength}
          placeholder={placeholder}
          inputMode={isNumeric(column.dataKind) ? 'decimal' : undefined}
          autoComplete="off"
          spellCheck={column.dataKind === 'String'}
          onChange={(event) => onChange(event.target.value)}
        />
      )
  }
}

/** A table cell that shows one value of a row. */
export function ValueCell({ column, value }: { column: Column; value: Value }) {
  if (value === null) {
    return <td className="null">null</td>
  }

  const text = displayText(value)
  return (
    <td className={isNumeric(column.dataKind) ? 'num' : undefined} title={text.length > 40 ? text : undefined}>
      {text}
    </td>
  )
}
