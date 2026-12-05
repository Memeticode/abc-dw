import type { DataKind } from '../../api/references'
import type { SizeDraft } from './values'

interface ColumnSizeFieldsProps {
  dataKind: DataKind
  size: SizeDraft
  /** Which column the fields are for, in words that finish their labels, such as "of column 2". */
  describes: string
  onChange: (size: SizeDraft) => void
}

/** Only digits can be typed into a size, so what is sent is always a whole number or nothing. */
const digitsOf = (text: string) => text.replace(/\D/g, '')

/**
 * The fields for the size of a column: a max length for text, a precision and a scale for
 * decimal numbers, and nothing for the other kinds, which have no size to choose.
 */
export function ColumnSizeFields({ dataKind, size, describes, onChange }: ColumnSizeFieldsProps) {
  if (dataKind === 'String') {
    return (
      <input
        type="text"
        inputMode="numeric"
        className="size-field"
        aria-label={`Max length ${describes}`}
        title="The most characters the column holds. Leave empty for text of any length."
        placeholder="Any length"
        value={size.maxLength}
        onChange={(event) => onChange({ ...size, maxLength: digitsOf(event.target.value) })}
      />
    )
  }

  if (dataKind === 'Decimal') {
    return (
      <span className="size-pair">
        <input
          type="text"
          inputMode="numeric"
          aria-label={`Precision ${describes}`}
          title="How many digits the column holds in all, up to 38. Leave both empty for 38 and 10."
          placeholder="38"
          value={size.precision}
          onChange={(event) => onChange({ ...size, precision: digitsOf(event.target.value) })}
        />
        <input
          type="text"
          inputMode="numeric"
          aria-label={`Scale ${describes}`}
          title="How many of those digits are after the decimal point."
          placeholder="10"
          value={size.scale}
          onChange={(event) => onChange({ ...size, scale: digitsOf(event.target.value) })}
        />
      </span>
    )
  }

  return (
    <span className="muted" aria-hidden="true">
      –
    </span>
  )
}
