import { useId, useState, type FormEvent, type ReactNode } from 'react'
import type { CheckCondition, Column, Comparison } from '../../api/references'
import {
  askWords,
  asksFor,
  canBeChecked,
  canCompareColumns,
  comparisons,
  comparisonWords,
  describeCondition,
  examples,
  type Ask,
} from './checkText'

interface AddCheckFormProps {
  /**
   * What the check is for, of which the form reads the columns: a reference, which need not
   * exist yet, or the table of a transformation.
   */
  reference: { columns: (Pick<Column, 'name' | 'dataKind'> & { maxLength?: number | null })[] }
  /** What comes first in the form, such as the choice of what kind of constraint to add. */
  before?: ReactNode
  onClose: () => void
  /** Called with the condition the user asks for, which is then shown and confirmed. */
  onReview: (condition: CheckCondition) => void
  /** What the button that hands the check on says. Left out, it is to be looked over next. */
  submitLabel?: string
  /**
   * How a value is required of a column, which a check does not do. Left out, it is said as
   * it is done for a reference. Empty where the columns cannot be edited.
   */
  toRequireAValue?: string
}

/**
 * The form for adding a check to a reference, as the body and footer of a dialog: the column
 * it is about, what it asks of the column, and the values or the other column that takes.
 * Nothing is changed here: the check is handed on to be looked over first.
 */
export function AddCheckForm({
  reference,
  before,
  onClose,
  onReview,
  submitLabel = 'Review change',
  toRequireAValue = 'To require a value, edit the column so that it does not allow null.',
}: AddCheckFormProps) {
  const formId = useId()
  const [columnName, setColumnName] = useState('')
  const [ask, setAsk] = useState<Ask | ''>('')
  const [value, setValue] = useState('')
  const [low, setLow] = useState('')
  const [high, setHigh] = useState('')
  const [list, setList] = useState('')
  const [length, setLength] = useState('')
  const [pattern, setPattern] = useState('')
  const [comparison, setComparison] = useState<Comparison>('GreaterThanOrEqual')
  const [otherName, setOtherName] = useState('')

  const column = reference.columns.find((each) => each.name === columnName)
  const kind = column?.dataKind
  const asks = kind ? asksFor(kind) : []
  const others = column
    ? reference.columns.filter(
        (each) => each.name !== column.name && canCompareColumns(column.dataKind, each.dataKind, comparison),
      )
    : []
  const isText = kind === 'String'

  // A value of text is taken as it is typed, spaces and all. Any other is read without them.
  const values = list
    .split('\n')
    .map((line) => (isText ? line.replace(/\r$/, '') : line.trim()))
    .filter((line) => line !== '')

  const condition: CheckCondition | null = (() => {
    if (!column || ask === '') {
      return null
    }

    switch (ask) {
      case 'Between':
        return low.trim() !== '' && high.trim() !== '' ? { kind: 'Between', column: column.name, values: [low, high] } : null
      case 'OneOf':
        return values.length > 0 ? { kind: 'OneOf', column: column.name, values } : null
      case 'NotBlank':
        return { kind: 'NotBlank', column: column.name }
      case 'MinLength':
        return /^\d+$/.test(length.trim()) ? { kind: 'MinLength', column: column.name, length: Number(length) } : null
      case 'Like':
        return pattern !== '' ? { kind: 'Like', column: column.name, values: [pattern] } : null
      case 'CompareColumns':
        return others.some((each) => each.name === otherName)
          ? { kind: 'CompareColumns', column: column.name, comparison, otherColumn: otherName }
          : null
      default:
        return value !== '' && (isText || value.trim() !== '')
          ? { kind: 'Compare', column: column.name, comparison: ask, values: [value] }
          : null
    }
  })()

  const chooseColumn = (name: string) => {
    setColumnName(name)
    const chosen = reference.columns.find((each) => each.name === name)

    // What was asked of another column may not be something this one can be asked.
    if (!chosen || (ask !== '' && !asksFor(chosen.dataKind).includes(ask))) {
      setAsk('')
    }

    setValue('')
    setLow('')
    setHigh('')
    setList('')
    setOtherName('')
  }

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (condition) {
      onReview(condition)
    }
  }

  const example = kind ? examples[kind] : undefined
  const valueField = (id: string, label: string, text: string, set: (text: string) => void) => (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      {kind === 'Boolean' ? (
        <select id={id} value={text} onChange={(event) => set(event.target.value)}>
          <option value="">Choose a value</option>
          <option value="true">true</option>
          <option value="false">false</option>
        </select>
      ) : (
        <input
          id={id}
          type="text"
          className="mono"
          value={text}
          placeholder={example}
          autoComplete="off"
          spellCheck={false}
          onChange={(event) => set(event.target.value)}
        />
      )}
    </div>
  )

  return (
    <form className="dialog-form" onSubmit={submit} noValidate>
      <div className="dialog-body add-check">
        {before}

        <div className="field">
          <label htmlFor={`${formId}-column`}>Column</label>
          <select
            id={`${formId}-column`}
            className="mono"
            value={columnName}
            autoFocus
            onChange={(event) => chooseColumn(event.target.value)}
          >
            <option value="">Choose a column</option>
            {reference.columns.map((each) => (
              <option key={each.name} value={each.name} disabled={!canBeChecked(each.dataKind)}>
                {canBeChecked(each.dataKind) ? each.name : `${each.name} (${each.dataKind} cannot be compared)`}
              </option>
            ))}
          </select>
        </div>

        <div className="field">
          <label htmlFor={`${formId}-ask`}>What it asks</label>
          <select
            id={`${formId}-ask`}
            value={ask}
            disabled={!column}
            onChange={(event) => setAsk(event.target.value as Ask | '')}
          >
            <option value="">{column ? 'Choose what it asks' : 'Choose a column first'}</option>
            {asks.map((each) => (
              <option key={each} value={each}>
                {askWords[each]}
              </option>
            ))}
          </select>
        </div>

        {comparisons.includes(ask as Comparison) && valueField(`${formId}-value`, 'Value', value, setValue)}

        {ask === 'Between' && (
          <div className="field-row even">
            {valueField(`${formId}-low`, 'From', low, setLow)}
            {valueField(`${formId}-high`, 'To', high, setHigh)}
          </div>
        )}

        {ask === 'OneOf' && (
          <div className="field">
            <label htmlFor={`${formId}-list`}>
              <span>Values</span>
              <span className="field-kind">One on each line</span>
            </label>
            <textarea
              id={`${formId}-list`}
              className="mono"
              rows={4}
              value={list}
              placeholder={isText ? 'active\nretired' : example}
              spellCheck={false}
              onChange={(event) => setList(event.target.value)}
            />
          </div>
        )}

        {ask === 'MinLength' && (
          <div className="field">
            <label htmlFor={`${formId}-length`}>Fewest characters</label>
            <input
              id={`${formId}-length`}
              type="number"
              min={1}
              max={column?.maxLength ?? undefined}
              value={length}
              onChange={(event) => setLength(event.target.value)}
            />
          </div>
        )}

        {ask === 'Like' && (
          <div className="field">
            <label htmlFor={`${formId}-pattern`}>Pattern</label>
            <input
              id={`${formId}-pattern`}
              type="text"
              className="mono"
              value={pattern}
              placeholder="A%"
              autoComplete="off"
              spellCheck={false}
              onChange={(event) => setPattern(event.target.value)}
            />
            <p className="field-hint">
              <span className="mono">%</span> stands for any text, and <span className="mono">_</span> for any one
              character. Every other character stands for itself, capitals included.
            </p>
          </div>
        )}

        {ask === 'CompareColumns' && (
          <div className="field-row even">
            <div className="field">
              <label htmlFor={`${formId}-comparison`}>How it compares</label>
              <select
                id={`${formId}-comparison`}
                value={comparison}
                onChange={(event) => setComparison(event.target.value as Comparison)}
              >
                {comparisons.map((each) => (
                  <option key={each} value={each}>
                    {comparisonWords[each]}
                  </option>
                ))}
              </select>
            </div>
            <div className="field">
              <label htmlFor={`${formId}-other`}>Other column</label>
              <select
                id={`${formId}-other`}
                className="mono"
                value={otherName}
                disabled={others.length === 0}
                onChange={(event) => setOtherName(event.target.value)}
              >
                <option value="">{others.length === 0 ? 'No column compares' : 'Choose a column'}</option>
                {others.map((each) => (
                  <option key={each.name} value={each.name}>
                    {each.name}
                  </option>
                ))}
              </select>
            </div>
          </div>
        )}

        {condition && (
          <p className="check-words">
            Every row: <strong>{describeCondition(condition, reference.columns)}</strong>
          </p>
        )}

        <p className="field-hint">
          A row that holds no value in a column the check reads meets it. {toRequireAValue} Text is compared
          character for character: capitals and spaces at the end count.
        </p>
      </div>

      <footer className="dialog-footer">
        <button type="button" className="button" onClick={onClose}>
          Cancel
        </button>
        <button type="submit" className="button primary" disabled={!condition}>
          {submitLabel}
        </button>
      </footer>
    </form>
  )
}
