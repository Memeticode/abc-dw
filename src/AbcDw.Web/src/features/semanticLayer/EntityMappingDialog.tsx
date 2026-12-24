import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import {
  labelOf,
  saveEntityMapping,
  semanticKeys,
  type Entity,
  type EntityMapping,
  type SemanticLayer,
} from '../../api/semantic'
import { getReadable, transformationKeys } from '../../api/transformations'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { KeyIcon } from '../../components/icons'
import { datasetText, likelyColumn, readablesOf } from './mapping'
import { ColumnChoice, DatasetField, MappingTable } from './MappingFields'
import { kindHeldWord } from './words'

/**
 * The form that says where the things of an entity are read: the dataset that holds one row
 * for each, and the column of each field. When a dataset is chosen, each field that has no
 * column yet is given the one named as it is, when there is one. Whether the dataset has the
 * columns and they hold what the fields are is for the server to say.
 */
export function EntityMappingDialog({
  layer,
  entity,
  mapping,
  onClose,
  onSaved,
}: {
  layer: SemanticLayer
  entity: Entity
  /** The mapping to change. Left out, the entity is mapped for the first time. */
  mapping?: EntityMapping
  onClose: () => void
  onSaved: () => void
}) {
  const formId = useId()
  const queryClient = useQueryClient()
  const readable = useQuery({ queryKey: transformationKeys.readable, queryFn: getReadable })
  const readables = readable.data === undefined ? undefined : readablesOf(readable.data)

  const [dataset, setDataset] = useState(mapping ? datasetText(mapping.core.dataset) : '')
  const [columnOf, setColumnOf] = useState<Record<string, string>>(() =>
    Object.fromEntries((mapping?.core.fields ?? []).map((each) => [each.field, each.column.name])),
  )
  const [why, setWhy] = useState('')

  // The fields that can be read from a dataset, and those that cannot yet, each with what it holds.
  const keys = new Set(entity.keyFields)
  const entityLabel = (id: string) => labelOf(layer.entities.find((each) => each.id === id) ?? { id })
  const fields = [
    ...entity.attributeFields.map((field) => ({
      id: field.id,
      holds: kindHeldWord(field.kind, field.forms),
      readable: field.forms.length === 0,
    })),
    ...entity.relationFields.map((field) => ({ id: field.id, holds: `Key of ${entityLabel(field.target)}`, readable: true })),
  ]

  const chosen = readables?.find((each) => each.key === dataset)
  const columns = chosen?.columns ?? []

  const choose = (key: string) => {
    setDataset(key)
    const next = readables?.find((each) => each.key === key)
    if (next === undefined) return
    // A column that the other dataset has too is kept, and a field without one is given the likely one.
    setColumnOf((was) =>
      Object.fromEntries(
        fields
          .filter((field) => field.readable)
          .map((field) => [
            field.id,
            next.columns.some((column) => column.name === was[field.id]) ? was[field.id] : likelyColumn(field.id, next.columns),
          ]),
      ),
    )
  }

  const save = useMutation({
    mutationFn: () => {
      const [schema, ...name] = dataset.split('.')
      return saveEntityMapping(
        {
          entity: entity.id,
          core: {
            dataset: chosen?.dataset ?? mapping?.core.dataset ?? { schema, name: name.join('.') },
            fields: fields
              .filter((field) => field.readable && (columnOf[field.id] ?? '') !== '')
              .map((field) => ({ field: field.id, column: { name: columnOf[field.id] } })),
          },
        },
        why,
      )
    },
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: semanticKeys.layer })
      onSaved()
    },
  })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    save.mutate()
  }

  return (
    <Dialog title={`${mapping ? 'Change the mapping' : 'Map'} of entity ${entity.id}`} onClose={onClose} wide>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <DatasetField
            readables={readables}
            error={readable.error}
            onRetry={() => void readable.refetch()}
            value={dataset}
            hint={`The table or view that holds one row for each ${labelOf(entity)}. One that holds it on many rows is no dataset for it: a transformation makes one first.`}
            onChoose={choose}
          />

          <MappingTable
            legend="Fields"
            hint="The column each field is read from. Every key field is read. A field that is left out stays a field of the entity, and just cannot be read yet."
            headings={[
              { text: 'Holds', className: 'for-target' },
              { text: 'Column', className: 'for-column' },
            ]}
          >
            {fields.map((field) => (
              <tr key={field.id}>
                <td className="mono">
                  {keys.has(field.id) && <KeyIcon />} {field.id}
                </td>
                <td>{field.holds}</td>
                <td>
                  {field.readable ? (
                    <ColumnChoice
                      label={`Column of ${field.id}`}
                      columns={columns}
                      value={columnOf[field.id] ?? ''}
                      none={dataset === '' ? 'Choose a dataset first' : 'Not read'}
                      disabled={dataset === ''}
                      onChoose={(column) => setColumnOf((was) => ({ ...was, [field.id]: column }))}
                    />
                  ) : (
                    <span className="muted">A list or a map cannot be read from a dataset yet.</span>
                  )}
                </td>
              </tr>
            ))}
          </MappingTable>

          <div className="field comment-field">
            <label htmlFor={`${formId}-why`}>
              <span>Why</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-why`}
              rows={2}
              maxLength={2000}
              placeholder={`Why the entity is ${mapping ? 'mapped otherwise' : 'mapped'}. It is kept in the history of its mapping.`}
              value={why}
              onChange={(event) => setWhy(event.target.value)}
            />
          </div>

          {save.isError && <ErrorNote error={save.error} />}
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={save.isPending || dataset === ''}>
            {save.isPending ? 'Saving…' : mapping ? 'Save changes' : 'Map entity'}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
