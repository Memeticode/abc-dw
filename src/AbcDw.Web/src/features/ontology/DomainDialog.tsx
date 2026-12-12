import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { addDomain, changeDomain, ontologyKeys, type OntologyDomain, type OntologyDomainDraft } from '../../api/ontology'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { isPlainId, suggestId } from './ontologyText'

interface DomainDialogProps {
  /** The knowledge domain that is changed, or null for one that is added. */
  existing: OntologyDomain | null
  onClose: () => void
  /** Called once it has been saved. */
  onSaved: () => void
}

/**
 * Asks what a knowledge domain is called and what belongs to it, and adds it or changes it.
 * Its ID is what objects are filed under, so it is given once and not changed.
 */
export function DomainDialog({ existing, onClose, onSaved }: DomainDialogProps) {
  const queryClient = useQueryClient()
  const formId = useId()
  const [name, setName] = useState(existing?.name ?? '')
  const [id, setId] = useState(existing?.id ?? '')
  const [idTyped, setIdTyped] = useState(false)
  const [description, setDescription] = useState(existing?.description ?? '')

  const draft: OntologyDomainDraft = {
    id: id.trim(),
    name: name.trim(),
    description: description.trim() === '' ? null : description.trim(),
  }
  const idRefused = existing === null && draft.id !== '' && !isPlainId(draft.id)
  const incomplete = draft.name === '' || draft.id === '' || idRefused

  const save = useMutation({
    mutationFn: () => (existing ? changeDomain(draft) : addDomain(draft)),
    onSuccess: async () => {
      // The domains are named in the lists and on the pages of the objects.
      await queryClient.invalidateQueries({ queryKey: ontologyKeys.all })
      onSaved()
    },
  })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (!incomplete) save.mutate()
  }

  return (
    <Dialog title={existing ? `Change knowledge domain ${existing.id}` : 'New knowledge domain'} onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <div className="field">
            <label htmlFor={`${formId}-name`}>Name</label>
            <input
              id={`${formId}-name`}
              type="text"
              value={name}
              maxLength={200}
              autoFocus
              onChange={(event) => {
                setName(event.target.value)
                // The ID follows the name until one is typed.
                if (existing === null && !idTyped) setId(suggestId(event.target.value))
              }}
            />
            <p className="field-hint">What people call it, such as Sales. It can be changed at any time.</p>
          </div>

          <div className="field">
            <label htmlFor={`${formId}-id`}>ID</label>
            <input
              id={`${formId}-id`}
              type="text"
              className="mono"
              value={id}
              disabled={existing !== null}
              autoComplete="off"
              spellCheck={false}
              aria-invalid={idRefused}
              onChange={(event) => {
                setId(event.target.value)
                setIdTyped(true)
              }}
            />
            {idRefused ? (
              <p className="field-error">
                That is not written as an ID: lower-case words of letters and digits, joined by single hyphens and
                starting with a letter, such as master-data.
              </p>
            ) : (
              <p className="field-hint">
                {existing
                  ? 'Objects are filed under the ID, so it cannot be changed.'
                  : 'Lower-case words joined by single hyphens. Objects are filed under it, so it cannot be changed later.'}
              </p>
            )}
          </div>

          <div className="field">
            <label htmlFor={`${formId}-description`}>
              <span>Description</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-description`}
              rows={3}
              maxLength={2000}
              value={description}
              placeholder="What belongs to it, in a few sentences."
              onChange={(event) => setDescription(event.target.value)}
            />
          </div>

          {save.isError && <ErrorNote error={save.error} />}
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={save.isPending || incomplete}>
            {save.isPending ? 'Saving…' : existing ? 'Change domain' : 'Add domain'}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
