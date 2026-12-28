import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import {
  labelOf,
  savePopulationMapping,
  semanticKeys,
  type Population,
  type PopulationMapping,
  type SemanticLayer,
} from '../../api/semantic'
import { getReadable, transformationKeys } from '../../api/transformations'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { fieldsOf } from './inherited'
import { datasetText, likelyColumn, readablesOf } from './mapping'
import { ColumnChoice, DatasetField, MappingTable } from './MappingFields'
import { kindHeldWord, kindWord } from './words'

/**
 * The form that says where what a population says of its members is read: a dataset that
 * holds it worked out, one row for each combination of segment values, with the column of
 * each segment and of each attribute field. When a dataset is chosen, each field that has no
 * column yet is given the one named as it is, when there is one. Whether the dataset has the
 * columns and they hold what the fields are is for the server to say.
 */
export function PopulationMappingDialog({
  layer,
  population,
  mapping,
  onClose,
  onSaved,
}: {
  layer: SemanticLayer
  population: Population
  /** The mapping to change. Left out, the population is mapped for the first time. */
  mapping?: PopulationMapping
  onClose: () => void
  onSaved: () => void
}) {
  const formId = useId()
  const queryClient = useQueryClient()
  const readable = useQuery({ queryKey: transformationKeys.readable, queryFn: getReadable })
  const readables = readable.data === undefined ? undefined : readablesOf(readable.data)

  const [dataset, setDataset] = useState(mapping ? datasetText(mapping.dataset) : '')
  const [columnOf, setColumnOf] = useState<Record<string, string>>(() =>
    Object.fromEntries([...(mapping?.segments ?? []), ...(mapping?.attributes ?? [])].map((each) => [each.field, each.column.name])),
  )
  const [allOf, setAllOf] = useState<Record<string, string>>(() =>
    Object.fromEntries((mapping?.segments ?? []).map((each) => [each.field, each.all ?? ''])),
  )
  const [why, setWhy] = useState('')

  const entityLabel = (id: string) => labelOf(layer.entities.find((each) => each.id === id) ?? { id })
  // Every field the population has can be read from the dataset, the ones it has from its entity too.
  const had = fieldsOf(population, layer)
  const segments = had.segments.map(({ field }) => ({
    id: field.id,
    holds: field.target !== undefined ? `Key of ${entityLabel(field.target)}` : kindWord(field.kind ?? 'text'),
  }))
  // A field has one source: one that is worked out by its expression is not read from a dataset too.
  const attributes = had.attributes.map(({ field }) => ({
    id: field.id,
    holds: kindHeldWord(field.kind, field.forms),
    cannot:
      field.expression !== undefined
        ? 'It is worked out by its expression.'
        : field.forms.length > 0
          ? 'A list or a map cannot be read from a dataset yet.'
          : null,
  }))
  const read = [...segments.map((field) => field.id), ...attributes.filter((field) => field.cannot === null).map((field) => field.id)]

  const chosen = readables?.find((each) => each.key === dataset)
  const columns = chosen?.columns ?? []

  const choose = (key: string) => {
    setDataset(key)
    const next = readables?.find((each) => each.key === key)
    if (next === undefined) return
    // A column that the other dataset has too is kept, and a field without one is given the likely one.
    setColumnOf((was) =>
      Object.fromEntries(
        read.map((id) => [id, next.columns.some((column) => column.name === was[id]) ? was[id] : likelyColumn(id, next.columns)]),
      ),
    )
  }

  const has = (id: string) => (columnOf[id] ?? '') !== ''
  const save = useMutation({
    mutationFn: () => {
      const [schema, ...name] = dataset.split('.')
      return savePopulationMapping(
        {
          population: population.id,
          dataset: chosen?.dataset ?? mapping?.dataset ?? { schema, name: name.join('.') },
          segments: segments
            .filter((field) => has(field.id))
            .map((field) => ({
              field: field.id,
              column: { name: columnOf[field.id] },
              all: (allOf[field.id] ?? '').trim() === '' ? undefined : allOf[field.id].trim(),
            })),
          attributes: attributes
            .filter((field) => field.cannot === null && has(field.id))
            .map((field) => ({ field: field.id, column: { name: columnOf[field.id] } })),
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

  const none = dataset === '' ? 'Choose a dataset first' : 'Not read'
  return (
    <Dialog title={`${mapping ? 'Change the mapping' : 'Map'} of population ${population.id}`} onClose={onClose} wide>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <DatasetField
            readables={readables}
            error={readable.error}
            onRetry={() => void readable.refetch()}
            value={dataset}
            hint="The table or view that holds what is said of the members already worked out: one row for all of them, and one for each combination of segment values it answers for. A row is looked up, and nothing is added up."
            onChoose={choose}
          />

          {segments.length > 0 && (
            <MappingTable
              legend="Segments"
              hint="The column that says which members a row is about. A row that is about all members whatever a segment leaves that column empty, unless a value is stated that marks such a row."
              headings={[
                { text: 'Told apart by', className: 'for-kind' },
                { text: 'Column', className: 'for-column' },
                { text: 'All members marked by', className: 'for-target' },
              ]}
            >
              {segments.map((field) => (
                <tr key={field.id}>
                  <td className="mono">{field.id}</td>
                  <td>{field.holds}</td>
                  <td>
                    <ColumnChoice
                      label={`Column of segment ${field.id}`}
                      columns={columns}
                      value={columnOf[field.id] ?? ''}
                      none={dataset === '' ? 'Choose a dataset first' : 'Not in the dataset'}
                      disabled={dataset === ''}
                      onChoose={(column) => setColumnOf((was) => ({ ...was, [field.id]: column }))}
                    />
                  </td>
                  <td>
                    <input
                      type="text"
                      aria-label={`What marks all members in segment ${field.id}`}
                      placeholder="An empty column"
                      value={allOf[field.id] ?? ''}
                      disabled={!has(field.id)}
                      autoComplete="off"
                      spellCheck={false}
                      onChange={(event) => setAllOf((was) => ({ ...was, [field.id]: event.target.value }))}
                    />
                  </td>
                </tr>
              ))}
            </MappingTable>
          )}

          <MappingTable
            legend="Attribute fields"
            hint="The column each thing that is said of the members is read from. At least one is read."
            headings={[
              { text: 'Holds', className: 'for-kind' },
              { text: 'Column', className: 'for-column' },
            ]}
          >
            {attributes.map((field) => (
              <tr key={field.id}>
                <td className="mono">{field.id}</td>
                <td>{field.holds}</td>
                <td>
                  {field.cannot === null ? (
                    <ColumnChoice
                      label={`Column of attribute ${field.id}`}
                      columns={columns}
                      value={columnOf[field.id] ?? ''}
                      none={none}
                      disabled={dataset === ''}
                      onChoose={(column) => setColumnOf((was) => ({ ...was, [field.id]: column }))}
                    />
                  ) : (
                    <span className="muted">{field.cannot}</span>
                  )}
                </td>
              </tr>
            ))}
          </MappingTable>
          {attributes.length === 0 && (
            <p className="muted">The population has no attribute field, so a dataset has nothing to say of it yet.</p>
          )}

          <div className="field comment-field">
            <label htmlFor={`${formId}-why`}>
              <span>Why</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-why`}
              rows={2}
              maxLength={2000}
              placeholder={`Why the population is ${mapping ? 'mapped otherwise' : 'mapped'}. It is kept in the history of its mapping.`}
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
            {save.isPending ? 'Saving…' : mapping ? 'Save changes' : 'Map population'}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
