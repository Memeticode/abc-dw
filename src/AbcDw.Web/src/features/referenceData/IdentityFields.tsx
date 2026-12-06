import { wholeNumberOf, type IdentityDraft } from './values'

interface IdentityFieldsProps {
  identity: IdentityDraft
  /** Which column the fields are for, in words that finish their labels, such as "of column 2". */
  describes: string
  onChange: (identity: IdentityDraft) => void
}

/**
 * The fields for where an identity column starts and how it goes on: the number the first
 * row gets, and how much further on each row's number is. Left empty, both are 1.
 */
export function IdentityFields({ identity, describes, onChange }: IdentityFieldsProps) {
  return (
    <span className="identity-fields">
      <span aria-hidden="true">from</span>
      <input
        type="text"
        inputMode="numeric"
        aria-label={`Identity seed ${describes}`}
        title="The number the first row gets. Leave empty for 1."
        placeholder="1"
        value={identity.seed}
        onChange={(event) => onChange({ ...identity, seed: wholeNumberOf(event.target.value) })}
      />
      <span aria-hidden="true">by</span>
      <input
        type="text"
        inputMode="numeric"
        aria-label={`Identity increment ${describes}`}
        title="How much further on each row's number is. Leave empty for 1. A negative number counts down."
        placeholder="1"
        value={identity.increment}
        onChange={(event) => onChange({ ...identity, increment: wholeNumberOf(event.target.value) })}
      />
    </span>
  )
}
