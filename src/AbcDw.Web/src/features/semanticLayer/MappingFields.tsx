import { useId, type ReactNode } from 'react'
import { ErrorNote } from '../../components/Feedback'
import type { Readable } from './mapping'

/**
 * The choice of the dataset a mapping reads, among the tables of the transformations, the
 * references, and the datasets of the data sources. A dataset that a mapping names and that
 * is no longer among them is still shown, so that what is saved is what is seen.
 */
export function DatasetField({
  readables,
  error,
  onRetry,
  value,
  hint,
  none = 'Choose a table or view…',
  onChoose,
}: {
  /** What can be read, or nothing while it is being asked for. */
  readables: Readable[] | undefined
  /** Why what can be read could not be asked for, when it could not. */
  error: unknown
  onRetry: () => void
  /** The dataset that is chosen, as `datasetText` writes it, or empty while none is. */
  value: string
  hint: string
  /** What the choice says while no dataset is chosen. */
  none?: string
  onChoose: (key: string) => void
}) {
  const id = useId()
  const known = readables ?? []
  const groups = [...new Set(known.map((each) => each.group))]
  return (
    <div className="field">
      <label htmlFor={id}>Dataset</label>
      <select id={id} value={value} disabled={readables === undefined && error == null} onChange={(event) => onChoose(event.target.value)}>
        <option value="">{readables === undefined && value !== '' ? 'Reading what there is…' : none}</option>
        {value !== '' && !known.some((each) => each.key === value) && <option value={value}>{value}</option>}
        {groups.map((group) => (
          <optgroup key={group} label={group}>
            {known
              .filter((each) => each.group === group)
              .map((each) => (
                <option key={each.key} value={each.key}>
                  {each.label} ({each.key})
                </option>
              ))}
          </optgroup>
        ))}
      </select>
      <p className="field-hint">{hint}</p>
      {error !== null && error !== undefined && <ErrorNote error={error} onRetry={onRetry} />}
    </div>
  )
}

/**
 * The choice of the column a field is read from, among the columns of the dataset that is
 * chosen. A column that a mapping names and that the dataset no longer has is still shown.
 */
export function ColumnChoice({
  label,
  columns,
  value,
  none,
  disabled = false,
  onChoose,
}: {
  label: string
  columns: { name: string; dataKind: string }[]
  value: string
  /** What the choice says while no column is chosen, such as that the field is not read. */
  none: string
  disabled?: boolean
  onChoose: (column: string) => void
}) {
  return (
    <select aria-label={label} value={value} disabled={disabled} onChange={(event) => onChoose(event.target.value)}>
      <option value="">{none}</option>
      {value !== '' && !columns.some((column) => column.name === value) && <option value={value}>{value}</option>}
      {columns.map((column) => (
        <option key={column.name} value={column.name}>
          {column.name} ({column.dataKind})
        </option>
      ))}
    </select>
  )
}

/** A table of the fields a mapping reads, under its heading, each with the choice of its column. */
export function MappingTable({
  legend,
  hint,
  headings,
  children,
}: {
  legend: string
  hint: string
  /** The headings after Field. */
  headings: { text: string; className: string }[]
  children: ReactNode
}) {
  return (
    <fieldset className="field-drafts mapping-drafts">
      <legend>{legend}</legend>
      <p className="field-hint">{hint}</p>
      <table>
        <thead>
          <tr>
            <th scope="col">Field</th>
            {headings.map((heading) => (
              <th key={heading.text} scope="col" className={heading.className}>
                {heading.text}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>{children}</tbody>
      </table>
    </fieldset>
  )
}
