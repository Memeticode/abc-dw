import { maxPasswordLength, minPasswordLength } from '../api/session'

/** A new password, typed twice so that a slip of the hand is not what the user is left with. */
export function NewPasswordFields({
  formId,
  label,
  password,
  again,
  onPassword,
  onAgain,
}: {
  formId: string
  label: string
  password: string
  again: string
  onPassword: (value: string) => void
  onAgain: (value: string) => void
}) {
  return (
    <>
      <div className="field">
        <label htmlFor={`${formId}-new`}>{label}</label>
        <input
          id={`${formId}-new`}
          type="password"
          value={password}
          maxLength={maxPasswordLength}
          autoComplete="new-password"
          aria-describedby={`${formId}-new-hint`}
          onChange={(event) => onPassword(event.target.value)}
        />
        <p className="field-hint" id={`${formId}-new-hint`}>
          At least {minPasswordLength} characters. A few words in a row make a good one.
        </p>
      </div>
      <div className="field">
        <label htmlFor={`${formId}-again`}>{label}, again</label>
        <input
          id={`${formId}-again`}
          type="password"
          value={again}
          maxLength={maxPasswordLength}
          autoComplete="new-password"
          onChange={(event) => onAgain(event.target.value)}
        />
        {again !== '' && again !== password && <p className="field-error">The two are not the same.</p>}
      </div>
    </>
  )
}
