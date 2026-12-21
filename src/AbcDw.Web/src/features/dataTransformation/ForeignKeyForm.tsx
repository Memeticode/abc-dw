import { useQuery } from '@tanstack/react-query'
import { useId, useState, type FormEvent, type ReactNode } from 'react'
import { kindAndSize } from '../../api/dataKinds'
import { getReference, listReferences, queryKeys } from '../../api/references'
import {
  getTransformation,
  listTransformations,
  transformationKeys,
  type NewTransformationConstraint,
  type TransformationColumn,
} from '../../api/transformations'
import { ErrorNote } from '../../components/Feedback'

/** A column as a foreign key needs to know it: what it holds, and how much. */
type SizedColumn = Pick<TransformationColumn, 'name' | 'dataKind' | 'maxLength' | 'precision' | 'scale'>

const sizeOf = (column: SizedColumn) => kindAndSize(column.dataKind, column.maxLength, column.precision, column.scale)

/**
 * Why a column cannot refer to a key column, in a few words, or null when it can: the two
 * hold the same kind of value in the same size. The server decides: this only keeps a column
 * that it would refuse from being picked.
 */
function whyNotReferring(column: SizedColumn, keyColumn: SizedColumn): string | null {
  if (sizeOf(column) !== sizeOf(keyColumn)) {
    return `${sizeOf(column)}, not ${sizeOf(keyColumn)}`
  }

  return column.dataKind === 'Binary' ? 'binary values have no max length' : null
}

/** A key a foreign key can refer to: what it is called on the page, and its columns. */
interface Key {
  label: string
  columns: SizedColumn[]
}

interface ForeignKeyFormProps {
  /** The transformation whose table is to have the foreign key, which cannot refer to itself. */
  transformationId: string
  /** The columns of its table, its identity key among them when it has one. */
  columns: SizedColumn[]
  /** What comes first in the form, such as the choice of what kind of constraint to add. */
  before?: ReactNode
  onClose: () => void
  /** Called with the foreign key the user asks for, which is then shown and confirmed. */
  onReview: (constraint: NewTransformationConstraint) => void
}

/**
 * The form for a foreign key of a transformation's table, as the body and footer of a dialog:
 * the reference or the other transformation to refer to, which of its keys when it has two,
 * and for each column of that key the column of this table that is to refer to it. Nothing
 * is changed here: the foreign key is handed on to be looked over first.
 */
export function ForeignKeyForm({ transformationId, columns, before, onClose, onReview }: ForeignKeyFormProps) {
  const formId = useId()

  // What is referred to, as `Reference:<id>` or `Transformation:<id>`, and which of its keys.
  const [target, setTarget] = useState('')
  const [keyAt, setKeyAt] = useState(0)
  const [picked, setPicked] = useState<Record<string, string>>({})
  const separator = target.indexOf(':')
  const kind = target === '' ? null : (target.slice(0, separator) as 'Reference' | 'Transformation')
  const id = target.slice(separator + 1)

  const references = useQuery({ queryKey: queryKeys.references, queryFn: listReferences })
  const transformations = useQuery({ queryKey: transformationKeys.all, queryFn: listTransformations })
  const others = (transformations.data ?? []).filter((each) => each.id !== transformationId)

  const reference = useQuery({
    queryKey: queryKeys.definition(id),
    queryFn: () => getReference(id),
    enabled: kind === 'Reference',
  })
  const transformation = useQuery({
    queryKey: transformationKeys.one(id),
    queryFn: () => getTransformation(id),
    enabled: kind === 'Transformation',
  })
  const chosen = kind === 'Reference' ? reference : transformation

  // The keys of what was chosen: a reference has one, a transformation with an identity key two.
  const keys: Key[] = []
  if (kind === 'Reference' && reference.data) {
    const { keyColumns, columns: all } = reference.data
    keys.push({ label: 'Its key', columns: keyColumns.flatMap((name) => all.filter((column) => column.name === name)) })
  } else if (kind === 'Transformation' && transformation.data) {
    const { identityColumn, mergeKeyColumns, columns: all } = transformation.data
    const mergeKey = mergeKeyColumns.flatMap((name) => all.filter((column) => column.name === name))
    if (identityColumn !== null) {
      keys.push({
        label: `Its identity key, ${identityColumn}`,
        columns: [{ name: identityColumn, dataKind: 'Int64', maxLength: null, precision: null, scale: null }],
      })
    }
    keys.push({ label: `Its merge key, ${mergeKeyColumns.join(', ')}`, columns: mergeKey })
  }

  const key = keys[keyAt]?.columns ?? []
  const complete = key.length > 0 && key.every((keyColumn) => (picked[keyColumn.name] ?? '') !== '')

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (complete && kind !== null) {
      onReview({
        kind: 'ForeignKey',
        columns: key.map((keyColumn) => picked[keyColumn.name]),
        target: { kind, id, columns: key.map((keyColumn) => keyColumn.name) },
      })
    }
  }

  const listError = references.isError ? references : transformations.isError ? transformations : null

  return (
    <form className="dialog-form" onSubmit={submit} noValidate>
      <div className="dialog-body add-foreign-key">
        {before}
        {listError ? (
          <ErrorNote error={listError.error} onRetry={() => listError.refetch()} />
        ) : (
          <div className="field">
            <label htmlFor={`${formId}-target`}>Refers to</label>
            <select
              id={`${formId}-target`}
              className="mono"
              value={target}
              onChange={(event) => {
                setTarget(event.target.value)
                setKeyAt(0)
                setPicked({})
              }}
            >
              <option value="">Choose a reference or a transformation</option>
              <optgroup label="References">
                {(references.data ?? []).map((each) => (
                  <option key={each.id} value={`Reference:${each.id}`}>
                    {each.id}
                  </option>
                ))}
              </optgroup>
              <optgroup label="Transformations">
                {others.map((each) => (
                  <option key={each.id} value={`Transformation:${each.id}`}>
                    {each.id}
                  </option>
                ))}
              </optgroup>
            </select>
          </div>
        )}

        {target !== '' && chosen.isError && <ErrorNote error={chosen.error} onRetry={() => chosen.refetch()} />}

        {keys.length > 1 && (
          <div className="field">
            <label htmlFor={`${formId}-key`}>Key</label>
            <select
              id={`${formId}-key`}
              value={keyAt}
              onChange={(event) => {
                setKeyAt(Number(event.target.value))
                setPicked({})
              }}
            >
              {keys.map((each, at) => (
                <option key={each.label} value={at}>
                  {each.label}
                </option>
              ))}
            </select>
          </div>
        )}

        {key.length > 0 && (
          <ul className="key-pairs" aria-label={`The columns that refer to the key of ${id}`}>
            {key.map((keyColumn) => (
              <li key={keyColumn.name}>
                <select
                  className="mono"
                  aria-label={`The column that refers to ${keyColumn.name} of ${id}`}
                  value={picked[keyColumn.name] ?? ''}
                  onChange={(event) => setPicked((current) => ({ ...current, [keyColumn.name]: event.target.value }))}
                >
                  <option value="">Choose a column</option>
                  {columns.map((each) => {
                    const reason = whyNotReferring(each, keyColumn)
                    const elsewhere = key.some((other) => other.name !== keyColumn.name && picked[other.name] === each.name)
                    return (
                      <option key={each.name} value={each.name} disabled={reason !== null || elsewhere}>
                        {reason === null ? each.name : `${each.name} (${reason})`}
                      </option>
                    )
                  })}
                </select>
                <span className="muted">refers to</span>
                <span className="mono">{keyColumn.name}</span>
                <span className="field-kind">{sizeOf(keyColumn)}</span>
              </li>
            ))}
          </ul>
        )}

        <p className="field-hint">
          A foreign key refers to the key of a reference or of another transformation, which this one then depends on
          and is refreshed after. A row here must match a row there, or hold no value. A row there cannot be removed
          while rows here refer to it, so a refresh of the other transformation that would leave it out fails. A column
          refers to a key column of the same kind and size.
        </p>
      </div>

      <footer className="dialog-footer">
        <button type="button" className="button" onClick={onClose}>
          Cancel
        </button>
        <button type="submit" className="button primary" disabled={!complete}>
          Review change
        </button>
      </footer>
    </form>
  )
}
