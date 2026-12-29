import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent, type ReactNode } from 'react'
import { semanticKeys } from '../../api/semantic'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'

/**
 * Asks before something is removed, and why: a population, a field of one, or a report. The
 * server refuses what cannot be removed as things stand and says why, such as that something
 * else names a population: the dialog then stays open with those words.
 */
export function RemoveDialog({
  title,
  confirmLabel,
  children,
  remove,
  onClose,
  onRemoved,
}: {
  title: string
  confirmLabel: string
  /** What removing it means, in a sentence or two. */
  children: ReactNode
  /** Removes it, given why the user said it is removed, which may be empty. */
  remove: (why: string) => Promise<unknown>
  onClose: () => void
  onRemoved: () => void
}) {
  const formId = useId()
  const queryClient = useQueryClient()
  const [why, setWhy] = useState('')
  const removal = useMutation({
    mutationFn: () => remove(why),
    onSuccess: async () => {
      onRemoved()
      await queryClient.invalidateQueries({ queryKey: semanticKeys.layer })
    },
  })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    removal.mutate()
  }

  return (
    <Dialog title={title} onClose={onClose}>
      <form className="dialog-form" onSubmit={submit}>
        <div className="dialog-body">
          {children}
          <div className="field comment-field">
            <label htmlFor={`${formId}-why`}>
              <span>Why</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-why`}
              rows={2}
              maxLength={2000}
              placeholder="Why it is removed. It is kept in its history."
              value={why}
              autoFocus
              onChange={(event) => setWhy(event.target.value)}
            />
          </div>
          {removal.isError && <ErrorNote error={removal.error} />}
        </div>
        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button danger solid" disabled={removal.isPending}>
            {removal.isPending ? 'Removing…' : confirmLabel}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
