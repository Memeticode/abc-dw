import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { createDataSource, dataSourceKeys } from '../../api/dataSources'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'

interface NewDataSourceDialogProps {
  onClose: () => void
  /** Called with the new data source's ID once it has been created. */
  onCreated: (id: string) => void
}

/** Asks for the ID of a new data source, and creates it. */
export function NewDataSourceDialog({ onClose, onCreated }: NewDataSourceDialogProps) {
  const queryClient = useQueryClient()
  const formId = useId()
  const [id, setId] = useState('')

  const create = useMutation({
    mutationFn: () => createDataSource(id.trim()),
    onSuccess: async (source) => {
      // A data source of this ID that was read before it was deleted is not this one.
      void queryClient.resetQueries({ queryKey: dataSourceKeys.source(source.id) })
      await queryClient.invalidateQueries({ queryKey: dataSourceKeys.all, exact: true })
      onCreated(source.id)
    },
  })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    create.mutate()
  }

  return (
    <Dialog title="New data source" onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <p>
            A data source holds datasets, each made from a table or view that is already in this
            database. Creating one only records it: its schema is created with its first dataset.
          </p>

          <div className="field">
            <label htmlFor={`${formId}-id`}>ID</label>
            <input
              id={`${formId}-id`}
              type="text"
              className="mono"
              value={id}
              autoFocus
              autoComplete="off"
              spellCheck={false}
              aria-describedby={`${formId}-id-hint`}
              onChange={(event) => setId(event.target.value)}
            />
            <p className="field-hint" id={`${formId}-id-hint`}>
              Lower-case letters, digits, and underscores, up to 56 characters. Transformations read its
              datasets from the schema <span className="mono">source_{id.trim() === '' ? 'ID' : id.trim()}</span>,
              so the ID cannot be changed later.
            </p>
          </div>

          {create.isError && <ErrorNote error={create.error} />}
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={create.isPending || id.trim() === ''}>
            {create.isPending ? 'Creating…' : 'Create data source'}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
