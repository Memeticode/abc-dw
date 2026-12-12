import { Combobox, type ComboboxOption } from './Combobox'
import { CloseIcon } from './icons'

interface ManyPickerProps {
  /** The id of the field that adds one more, which its label names it by. */
  id: string
  /** Everything that can be chosen, also what is chosen already. */
  options: readonly ComboboxOption[]
  /** What is chosen, in the order it was chosen in. */
  values: readonly string[]
  onChange: (values: string[]) => void
  /** What the chosen ones are together, which names the list of them, such as `Populations it is a subset of`. */
  label: string
  placeholder?: string
  /** What the field says when no option that is left has what was typed. */
  nothingFound?: string
  /** The id of the element that says more about the field. */
  describedBy?: string
}

/**
 * A field to choose several of many in. What is chosen stands above the field, each with a
 * way to take it out again, and the field adds one more by typing, as a field for one does.
 */
export function ManyPicker({ id, options, values, onChange, label, placeholder, nothingFound, describedBy }: ManyPickerProps) {
  const byValue = new Map(options.map((option) => [option.value, option]))
  const left = options.filter((option) => !values.includes(option.value))

  return (
    <div className="many-picker">
      {values.length > 0 && (
        <ul className="chips" aria-label={label}>
          {values.map((value) => (
            <li key={value} className="chip" title={byValue.get(value)?.detail}>
              <span className="mono">{byValue.get(value)?.label ?? value}</span>
              <button
                type="button"
                aria-label={`Take out ${byValue.get(value)?.label ?? value}`}
                onClick={() => onChange(values.filter((each) => each !== value))}
              >
                <CloseIcon />
              </button>
            </li>
          ))}
        </ul>
      )}
      <Combobox
        id={id}
        options={left}
        value={null}
        adds
        placeholder={placeholder}
        nothingFound={nothingFound}
        describedBy={describedBy}
        onChange={(value) => onChange([...values, value])}
      />
    </div>
  )
}
