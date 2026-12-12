import { useEffect, useId, useMemo, useState, type KeyboardEvent } from 'react'

/** Something to choose in a field that finds by typing. */
export interface ComboboxOption {
  /** What choosing it gives. */
  value: string
  /** What it is listed as, and what the field holds once it is chosen. */
  label: string
  /** What is said beside it in grey, such as what it is called. Typing finds it by this as well. */
  detail?: string
}

interface ComboboxProps {
  /** The id of the field, which its label names it by. */
  id: string
  options: readonly ComboboxOption[]
  /** What is chosen, or null when nothing is. */
  value: string | null
  onChange: (value: string) => void
  placeholder?: string
  disabled?: boolean
  /** True for a field that adds what is chosen to a list beside it: it is empty again after each choice. */
  adds?: boolean
  /** What the list says when no option has what was typed. */
  nothingFound?: string
  /** The id of the element that says more about the field. */
  describedBy?: string
}

/** How many options the list shows at once. Where there are more, typing is the way to the rest. */
const mostShown = 60

/**
 * A field to choose one of many in: typing lists the options that have what was typed in
 * what they are listed as or in what is said beside it, whatever its capitals. The arrow keys
 * move through the list, Enter chooses, and Escape closes the list and leaves what was chosen.
 * A click in the field lists every option.
 */
export function Combobox({
  id,
  options,
  value,
  onChange,
  placeholder,
  disabled = false,
  adds = false,
  nothingFound = 'Nothing has that in its name.',
  describedBy,
}: ComboboxProps) {
  const listId = useId()
  // What was typed since the list was opened. Null while the list is closed and the field holds what is chosen.
  const [typed, setTyped] = useState<string | null>(null)
  const [active, setActive] = useState(0)
  const open = typed !== null

  const chosen = adds ? '' : (options.find((option) => option.value === value)?.label ?? value ?? '')
  const wanted = (typed ?? '').trim().toLowerCase()
  const found = useMemo(
    () =>
      wanted === ''
        ? options
        : options.filter(
            (option) =>
              option.label.toLowerCase().includes(wanted) || (option.detail ?? '').toLowerCase().includes(wanted),
          ),
    [options, wanted],
  )
  const shown = found.slice(0, mostShown)
  const activeId = open && shown[active] !== undefined ? `${listId}-${active}` : undefined

  // The option the keys have reached is kept in sight.
  useEffect(() => {
    if (activeId !== undefined) document.getElementById(activeId)?.scrollIntoView({ block: 'nearest' })
  }, [activeId])

  const openList = () => {
    setTyped('')
    setActive(0)
  }

  const choose = (option: ComboboxOption) => {
    onChange(option.value)
    setTyped(null)
  }

  const onKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault()
      if (!open) {
        openList()
      } else if (shown.length > 0) {
        const step = event.key === 'ArrowDown' ? 1 : -1
        setActive((was) => (was + step + shown.length) % shown.length)
      }
    } else if (event.key === 'Enter' && open) {
      // Enter chooses here. It does not send the form the field is in.
      event.preventDefault()
      if (shown[active] !== undefined) choose(shown[active])
    } else if (event.key === 'Escape' && open) {
      // Escape closes the list, and not a dialog the field is in.
      event.preventDefault()
      event.stopPropagation()
      setTyped(null)
    }
  }

  return (
    <div className="combobox">
      <input
        id={id}
        type="text"
        role="combobox"
        className="mono"
        aria-expanded={open}
        aria-controls={listId}
        aria-autocomplete="list"
        aria-activedescendant={activeId}
        aria-describedby={describedBy}
        autoComplete="off"
        spellCheck={false}
        disabled={disabled}
        // While the list is open and nothing is typed yet, what is chosen stays in sight behind the cursor.
        placeholder={open && chosen !== '' ? chosen : placeholder}
        value={typed ?? chosen}
        onChange={(event) => {
          setTyped(event.target.value)
          setActive(0)
        }}
        onClick={() => {
          if (!open) openList()
        }}
        onKeyDown={onKeyDown}
        onBlur={() => setTyped(null)}
      />
      {open && (
        <ul id={listId} className="combobox-list" role="listbox">
          {shown.length === 0 && (
            <li className="combobox-note" role="presentation">
              {options.length === 0 ? 'There is nothing to choose from.' : nothingFound}
            </li>
          )}
          {shown.map((option, index) => (
            <li
              key={option.value}
              id={`${listId}-${index}`}
              role="option"
              aria-selected={index === active}
              className={index === active ? 'active' : undefined}
              // The field keeps the keyboard while an option is pressed, so the list is still there for the click.
              onMouseDown={(event) => event.preventDefault()}
              onMouseEnter={() => setActive(index)}
              onClick={() => choose(option)}
            >
              <span className="mono">{option.label}</span>
              {option.detail !== undefined && <span className="combobox-detail">{option.detail}</span>}
            </li>
          ))}
          {found.length > shown.length && (
            <li className="combobox-note" role="presentation">
              {(found.length - shown.length).toLocaleString()} more. Type to narrow them down.
            </li>
          )}
        </ul>
      )}
    </div>
  )
}
