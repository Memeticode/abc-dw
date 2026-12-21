import { skipToken, useQuery } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { kindAndSize } from '../../api/dataKinds'
import {
  dataSourceKeys,
  getRelationColumns,
  listDataSources,
  listRelations,
  readingText,
  relationText,
  type ColumnReading,
  type DataSource,
  type RegisterDatasetRequest,
  type Relation,
  type RelationColumn,
  type RelationKind,
  type RelationName,
} from '../../api/dataSources'
import { maxDescriptionLength } from '../../api/references'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { commentToSend } from '../referenceData/values'
import { datasetText, datasetsByRelation } from './registered'

const kindLabels: Record<RelationKind, string> = {
  Table: 'table',
  View: 'view',
  MaterializedView: 'materialized view',
  ForeignTable: 'foreign table',
  Synonym: 'synonym',
}

/**
 * The ID to offer for a dataset made from a relation: its name in lower case, when that can
 * be an ID. The server decides what an ID can be; this only saves typing the usual one.
 */
function suggestId(relation: RelationName): string {
  const id = relation.name.toLowerCase()
  return /^[a-z_][a-z0-9_]*$/.test(id) && id.length <= 63 ? id : ''
}

/** The relations of each schema, in the order the server lists them. */
function bySchema(relations: Relation[]): [string, Relation[]][] {
  const groups = new Map<string, Relation[]>()
  for (const relation of relations) {
    groups.set(relation.schema, [...(groups.get(relation.schema) ?? []), relation])
  }

  return [...groups]
}

interface RegisterDatasetDialogProps {
  source: DataSource
  /** The table or view the dialog starts with, when one was picked before it opened. */
  relation?: RelationName
  onClose: () => void
  /** Called with the dataset that was asked for, which is then shown as it would be made and confirmed. */
  onReview: (request: RegisterDatasetRequest) => void
}

/**
 * Asks which table or view a new dataset reads, what the dataset is called, and which of the
 * relation's columns it has. A column keeps the name it has there. A table or view that is a
 * dataset already is shown as one and cannot be chosen. Nothing is registered
 * here: the choice goes on to be shown as the change it would make.
 */
export function RegisterDatasetDialog({ source, relation: picked, onClose, onReview }: RegisterDatasetDialogProps) {
  const formId = useId()
  const [relation, setRelation] = useState<RelationName | null>(picked ?? null)
  const [id, setId] = useState(picked ? suggestId(picked) : '')
  const [description, setDescription] = useState('')
  // Whether the dataset is to have each column, for the ones the user has ticked or unticked.
  // Left alone, it has every column that can be part of one.
  const [choices, setChoices] = useState<Record<string, boolean>>({})
  // How each column is read that can be read in more than one way, for the ones the user has said. Left alone, as what it is.
  const [readings, setReadings] = useState<Record<string, ColumnReading>>({})

  // What is in the database can change without AbcDw knowing, so both are asked for each time.
  const relations = useQuery({
    queryKey: dataSourceKeys.relations(source.id),
    queryFn: () => listRelations(source.id),
    staleTime: 0,
  })
  const columns = useQuery({
    queryKey: dataSourceKeys.relationColumns(source.id, relation ?? { schema: '', name: '' }),
    queryFn: relation ? () => getRelationColumns(source.id, relation) : skipToken,
    staleTime: 0,
  })

  const sources = useQuery({ queryKey: dataSourceKeys.all, queryFn: listDataSources })
  const registered = datasetsByRelation(source, sources.data ?? [])
  const datasetOf = (each: RelationName) => registered.get(relationText(each))?.[0]
  const already = relation ? datasetOf(relation) : undefined

  const isIncluded = (column: RelationColumn) => column.unusable === null && (choices[column.name] ?? true)
  const choose = (column: RelationColumn, included: boolean) =>
    setChoices((current) => ({ ...current, [column.name]: included }))

  const usable = (columns.data ?? []).filter((column) => column.unusable === null)
  const included = usable.filter(isIncluded)
  const canReview = relation !== null && already === undefined && id.trim() !== '' && included.length > 0

  // A relation is told from the others by its schema and name, which is also what the list offers.
  const chooseRelation = (text: string) => {
    const chosen = relations.data?.find((each) => relationText(each) === text) ?? null

    // An ID that was offered is replaced by the one for the new relation. An ID that was typed is kept.
    const offered = relation ? suggestId(relation) : ''
    if (id === offered) {
      setId(chosen ? suggestId(chosen) : '')
    }

    setRelation(chosen)
    setChoices({})
    setReadings({})
  }

  const read = (column: RelationColumn, reading: ColumnReading | '') =>
    setReadings((current) => {
      const { [column.name]: _before, ...others } = current
      return reading === '' ? others : { ...others, [column.name]: reading }
    })
  const offersReadings = (columns.data ?? []).some((column) => column.readings.length > 0)

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (canReview) {
      onReview({
        id: id.trim(),
        backingRelation: { schema: relation.schema, name: relation.name },
        columns: included.map((column) => column.name),
        description: commentToSend(description),
        readings: Object.fromEntries(
          included.filter((column) => readings[column.name] !== undefined).map((column) => [column.name, readings[column.name]]),
        ),
      })
    }
  }

  return (
    <Dialog title={`Register a dataset of ${source.id}`} onClose={onClose} wide>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          {relations.isPending && <Loading label="Looking for tables and views…" />}
          {relations.isError && <ErrorNote error={relations.error} onRetry={() => relations.refetch()} />}
          {relations.data?.length === 0 && (
            <div className="note">
              {source.connectionId === null ? (
                <p>
                  There is nothing to register yet. A dataset is made from a table or view that is already in
                  this database, outside the schemas AbcDw keeps for itself.
                </p>
              ) : (
                <p>
                  There is nothing to register yet. The database <span className="mono">{source.database}</span>{' '}
                  has no table or view outside its system schemas.
                </p>
              )}
            </div>
          )}

          {relations.data && relations.data.length > 0 && (
            <>
              <div className="field">
                <label htmlFor={`${formId}-relation`}>Table or view</label>
                <select
                  id={`${formId}-relation`}
                  className="mono"
                  value={relation ? relationText(relation) : ''}
                  autoFocus
                  aria-describedby={`${formId}-relation-hint`}
                  onChange={(event) => chooseRelation(event.target.value)}
                >
                  <option value="">Choose a table or view</option>
                  {bySchema(relations.data).map(([schema, inSchema]) => (
                    <optgroup key={schema} label={schema}>
                      {inSchema.map((each) => {
                        const dataset = datasetOf(each)
                        return (
                          <option key={each.name} value={relationText(each)} disabled={dataset !== undefined}>
                            {each.name} ({dataset ? `already dataset ${datasetText(dataset, source)}` : kindLabels[each.kind]})
                          </option>
                        )
                      })}
                    </optgroup>
                  ))}
                </select>
                <p className="field-hint" id={`${formId}-relation-hint`}>
                  {relation ? (
                    <>
                      The dataset's rows come from <span className="mono">{relationText(relation)}</span>.
                    </>
                  ) : (
                    "What supplies the dataset's rows."
                  )}{' '}
                  It is read where it is: no rows are copied, and nothing about it is changed.
                </p>
                {relation && already && (
                  <div className="note warning" role="alert">
                    <p>
                      <span className="mono">{relationText(relation)}</span> is already registered as dataset{' '}
                      <span className="mono">{datasetText(already, source)}</span>. A table or view can be a dataset once.
                    </p>
                  </div>
                )}
              </div>

              <div className="field">
                <label htmlFor={`${formId}-id`}>Dataset ID</label>
                <input
                  id={`${formId}-id`}
                  type="text"
                  className="mono"
                  value={id}
                  autoComplete="off"
                  spellCheck={false}
                  aria-describedby={`${formId}-id-hint`}
                  onChange={(event) => setId(event.target.value)}
                />
                <p className="field-hint" id={`${formId}-id-hint`}>
                  Lower-case letters, digits, and underscores, up to 63 characters. Transformations read the
                  dataset as{' '}
                  <span className="mono">
                    {source.schema}.{id.trim() === '' ? 'ID' : id.trim()}
                  </span>
                  , so the ID cannot be changed later. It need not be the name of the table or view.
                </p>
              </div>

              <div className="field">
                <label htmlFor={`${formId}-description`}>
                  <span>Description</span>
                  <span className="field-kind">Optional</span>
                </label>
                <textarea
                  id={`${formId}-description`}
                  rows={2}
                  maxLength={maxDescriptionLength}
                  placeholder="What the dataset holds and what it is for."
                  aria-describedby={`${formId}-description-hint`}
                  value={description}
                  onChange={(event) => setDescription(event.target.value)}
                />
                <p className="field-hint" id={`${formId}-description-hint`}>
                  Kept in AbcDw, with every revision of it, and can be changed later.
                </p>
              </div>
            </>
          )}

          {relation && columns.isPending && <Loading label="Reading its columns…" />}
          {relation && columns.isError && <ErrorNote error={columns.error} onRetry={() => columns.refetch()} />}
          {relation && columns.data && (
            <fieldset className="column-choices of-relation">
              <legend>Columns</legend>
              <table>
                <thead>
                  <tr>
                    <th scope="col">
                      <input
                        type="checkbox"
                        aria-label="The dataset has every column"
                        title="Every column"
                        checked={usable.length > 0 && included.length === usable.length}
                        disabled={usable.length === 0}
                        onChange={(event) =>
                          setChoices(Object.fromEntries(usable.map((column) => [column.name, event.target.checked])))
                        }
                      />
                    </th>
                    <th scope="col">Column</th>
                    <th scope="col">Type</th>
                    <th scope="col">Kind of value</th>
                    <th scope="col">Allows null</th>
                  </tr>
                </thead>
                <tbody>
                  {columns.data.map((column) =>
                    column.dataKind !== null ? (
                      <tr key={column.name}>
                        <td>
                          <input
                            type="checkbox"
                            aria-label={`The dataset has the column ${column.name}`}
                            checked={isIncluded(column)}
                            onChange={(event) => choose(column, event.target.checked)}
                          />
                        </td>
                        <td className="mono">{column.name}</td>
                        <td className="mono muted">{column.typeName}</td>
                        <td>
                          {column.readings.length > 0 ? (
                            <select
                              aria-label={`How the column ${column.name} is read`}
                              value={readings[column.name] ?? ''}
                              onChange={(event) => read(column, event.target.value as ColumnReading | '')}
                            >
                              <option value="">{column.dataKind}: a flat shape</option>
                              {column.readings.map((reading) => (
                                <option key={reading} value={reading}>
                                  Geography: {readingText[reading]}
                                </option>
                              ))}
                            </select>
                          ) : (
                            kindAndSize(column.dataKind, column.maxLength, column.precision, column.scale)
                          )}
                        </td>
                        <td>{column.isNullable ? 'Yes' : 'No'}</td>
                      </tr>
                    ) : (
                      <tr key={column.name} className="unusable">
                        <td>
                          <input
                            type="checkbox"
                            aria-label={`The column ${column.name} cannot be part of a dataset`}
                            checked={false}
                            disabled
                            readOnly
                          />
                        </td>
                        <td className="mono">{column.name}</td>
                        <td className="mono muted">{column.typeName}</td>
                        <td colSpan={2} className="muted">
                          Cannot be part of a dataset. {column.unusable}
                        </td>
                      </tr>
                    ),
                  )}
                </tbody>
              </table>
              <p className="field-hint">
                The dataset has the columns that are ticked, in this order, each under the name and with the
                kind of value it has now. Those columns are what transformations can rely on: a later change
                to the table or view is reported, and never taken over on its own.
              </p>
              {offersReadings && (
                <p className="field-hint">
                  A shape that the database keeps as bare numbers does not say what they measure. It is read as a
                  flat shape unless it is said here to be a place on the earth, and which of its two numbers is
                  the longitude.
                </p>
              )}
            </fieldset>
          )}
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={!canReview}>
            Review
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
