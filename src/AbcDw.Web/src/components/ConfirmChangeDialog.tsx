import { useMutation, useQuery } from '@tanstack/react-query'
import { useId, useState, type FormEvent, type ReactNode } from 'react'
import type { Preview } from '../api/preview'
import { Dialog } from './Dialog'
import { ErrorNote, Loading } from './Feedback'

interface ConfirmChangeDialogProps {
  title: string
  /** What the change means for the user, in a sentence or two. */
  children: ReactNode
  confirmLabel: string
  /** What the button says instead when the change comes with warnings, which it then accepts. */
  confirmWithWarningsLabel?: string
  /** What the warnings of this change amount to, in a few words, such as that history will be lost. */
  warningsTitle?: string
  /** What stays and what goes when the warnings are accepted. */
  warningsNote?: string
  /** True for a change that loses data, which is confirmed with a red button. */
  danger?: boolean
  /** Text the user must type before the change can be confirmed, for a change that loses a lot. */
  typeToConfirm?: string
  /**
   * What the change is recorded in, for a change whose reason is kept, such as "the history of
   * the definition". The dialog then asks why the change is made, which is optional.
   */
  whyIsKeptIn?: string
  /** Asks the server what the change would do, without making it. */
  preview: () => Promise<Preview>
  /** Makes the change, given what the server said it would do and why the user said it is made, which may be empty. */
  apply: (plan: Preview, why: string) => Promise<unknown>
  onClose: () => void
  /** Called once the change has been made. */
  onDone: () => void
}

/**
 * Shows what a change to the structure of a database would do, step by step, before the user
 * decides to make it. The change can only be confirmed when the server says it would succeed.
 * What it would cost beyond what was asked for, such as history that would be lost, is shown
 * as a warning, and confirming is then a red button.
 */
export function ConfirmChangeDialog({
  title,
  children,
  confirmLabel,
  confirmWithWarningsLabel,
  warningsTitle = 'This change costs more than was asked for.',
  warningsNote,
  danger = false,
  typeToConfirm,
  whyIsKeptIn,
  preview,
  apply,
  onClose,
  onDone,
}: ConfirmChangeDialogProps) {
  const dialogId = useId()
  const [typed, setTyped] = useState('')
  const [why, setWhy] = useState('')

  // Each dialog asks once, and its answer is not kept after it closes.
  const plan = useQuery({
    queryKey: ['preview', dialogId],
    queryFn: preview,
    gcTime: 0,
    staleTime: Infinity,
    retry: false,
    refetchOnWindowFocus: false,
  })
  const change = useMutation({ mutationFn: (sure: Preview) => apply(sure, why), onSuccess: onDone })

  const canConfirm =
    plan.data?.wouldSucceed === true && (typeToConfirm === undefined || typed === typeToConfirm) && !change.isPending
  const warnings = plan.data?.wouldSucceed ? plan.data.warnings : []

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (canConfirm && plan.data) {
      change.mutate(plan.data)
    }
  }

  return (
    <Dialog title={title} onClose={onClose} wide>
      <form className="dialog-form" onSubmit={submit}>
        <div className="dialog-body">
          {children}

          {plan.isPending && <Loading label="Working out what this will do…" />}
          {plan.isError && <ErrorNote error={plan.error} onRetry={() => plan.refetch()} />}
          {plan.data && (
            <>
              {!plan.data.wouldSucceed && (
                <div className="note error" role="alert">
                  <p>This change cannot be made. {plan.data.failureReason}</p>
                </div>
              )}
              {warnings.length > 0 && (
                <div className="note warning" role="alert">
                  <p>
                    <strong>{warningsTitle}</strong>
                  </p>
                  <ul>
                    {warnings.map((warning) => (
                      <li key={warning}>{warning}</li>
                    ))}
                  </ul>
                  {warningsNote && <p>{warningsNote}</p>}
                </div>
              )}
              <h3>What this {plan.data.wouldSucceed ? 'will' : 'would'} do</h3>
              <ol className="steps">
                {plan.data.steps.map((step, index) => (
                  <li key={index}>{step.description}</li>
                ))}
              </ol>
              <details className="sql">
                <summary>Show the SQL</summary>
                <pre>{plan.data.steps.flatMap((step) => step.statements).join(';\n\n')}</pre>
              </details>
            </>
          )}

          {whyIsKeptIn !== undefined && plan.data?.wouldSucceed && (
            <div className="field comment-field">
              <label htmlFor={`${dialogId}-why`}>
                <span>Why</span>
                <span className="field-kind">Optional</span>
              </label>
              <textarea
                id={`${dialogId}-why`}
                rows={2}
                maxLength={2000}
                placeholder={`Why this change is made. It is kept in ${whyIsKeptIn}.`}
                value={why}
                onChange={(event) => setWhy(event.target.value)}
              />
            </div>
          )}

          {typeToConfirm !== undefined && plan.data?.wouldSucceed && (
            <div className="field">
              <label htmlFor={`${dialogId}-confirm`}>
                Type <strong className="mono">{typeToConfirm}</strong> to confirm
              </label>
              <input
                id={`${dialogId}-confirm`}
                type="text"
                className="mono"
                value={typed}
                autoComplete="off"
                spellCheck={false}
                onChange={(event) => setTyped(event.target.value)}
              />
            </div>
          )}

          {change.isError && <ErrorNote error={change.error} />}
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button
            type="submit"
            className={`button ${danger || warnings.length > 0 ? 'danger solid' : 'primary'}`}
            disabled={!canConfirm}
          >
            {change.isPending
              ? 'Working…'
              : warnings.length > 0 && confirmWithWarningsLabel
                ? confirmWithWarningsLabel
                : confirmLabel}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
