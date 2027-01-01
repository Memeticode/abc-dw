import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { Link } from 'react-router'
import {
  administrationKeys,
  environmentVariableKinds,
  getEnvironmentVariableChanges,
  listEnvironmentVariables,
  maxEnvironmentVariableNameLength,
  maxEnvironmentVariableValueLength,
  previewRemoveEnvironmentVariable,
  previewSetEnvironmentVariable,
  removeEnvironmentVariable,
  setEnvironmentVariable,
  type EnvironmentVariable,
  type EnvironmentVariableChange,
  type EnvironmentVariableKind,
  type EnvironmentVariableSettings,
} from '../../api/administration'
import { isNotSetUp } from '../../api/client'
import { transformationKeys } from '../../api/transformations'
import { maxDescriptionLength } from '../../api/references'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { PencilIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { pathOf, validationPathOf } from '../dataTransformation/paths'
import { formatMoment } from '../referenceData/values'

/** A name a variable can have: lower-case letters, digits, and underscores, after a letter. */
const namePattern = /^[a-z][a-z0-9_]*$/

/** How a value of each kind is written, for whoever is about to write one. */
const writtenAs: Record<EnvironmentVariableKind, string> = {
  Text: 'Text, kept as it is typed, with every space it has. It can be empty.',
  Integer: 'A number without decimals, such as 365 or -7.',
  Decimal: 'A number with a point before its decimals, such as 0.21.',
  Date: 'A day, written as year, month, and day, such as 2026-07-01.',
  Boolean: 'True or false.',
}

/** A value as the list shows it: as it is written, and said to be empty when it is empty text. */
function Value({ value }: { value: string }) {
  return value === '' ? <span className="muted">Empty text</span> : <span className="mono">{value}</span>
}

/**
 * The deployment's environment variables: named values that differ from one deployment to the
 * next, each with its kind, its value, and what it is for, and under them every change that
 * was made to one. An administrator sets and removes them, and everyone else reads them.
 */
export function EnvironmentVariablesCard() {
  const queryClient = useQueryClient()
  const variables = useQuery({ queryKey: administrationKeys.environmentVariables, queryFn: listEnvironmentVariables })
  const [creating, setCreating] = useState(false)
  const [changing, setChanging] = useState<EnvironmentVariable | null>(null)
  const [removing, setRemoving] = useState<EnvironmentVariable | null>(null)

  // A variable that is given another value has what names it made again, so the transformations,
  // with their validations, are read again too.
  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: administrationKeys.environmentVariables })
    void queryClient.invalidateQueries({ queryKey: transformationKeys.all })
  }

  if (variables.isPending) {
    return <Loading />
  }

  if (variables.isError) {
    // A database that was set up before variables were kept lacks their table, and says so here:
    // what the deployment calls itself, above, is kept in a table it has.
    return (
      <div className="connections-part">
        <header className="connections-head">
          <h3>Variables</h3>
        </header>
        {isNotSetUp(variables.error) ? (
          <div className="note" role="status">
            <p>
              Variables are kept in a table the database does not have yet. Set it up again under{' '}
              <Link to="/administration/engine">Engine</Link>, which creates the table and changes nothing else, and
              variables can be kept here.
            </p>
          </div>
        ) : (
          <ErrorNote error={variables.error} onRetry={() => variables.refetch()} />
        )}
      </div>
    )
  }

  return (
    <div className="connections-part">
      <header className="connections-head">
        <h3>Variables</h3>
        <button type="button" className="button primary small for-administrator" onClick={() => setCreating(true)}>
          <PlusIcon />
          New variable
        </button>
      </header>
      <p className="muted">
        A variable is a named value that is one thing in this deployment and another in the next, such as how many
        days of orders are kept or which month the financial year starts in. What is defined in the warehouse can
        then say the name and leave the value to the deployment it runs in: the SQL of a transformation or a
        validation names a variable with the tag <span className="mono">{'{env:name}'}</span>, and the database is
        given its value there. The directory of a data source of files can name one the same way, as{' '}
        <span className="mono">{'exports/{env:stage}'}</span>, and the source then reads the directory the value gives. A variable is no secret: every value it had is kept and shown, so a password or a key
        belongs under Secrets.
      </p>

      {variables.data.length === 0 ? (
        <p className="muted">There is no variable yet.</p>
      ) : (
        <div className="panel">
          <table className="grid plain definition connections" aria-label="Environment variables">
            <thead>
              <tr>
                <th scope="col">
                  <span className="th-label">Variable</span>
                </th>
                <th scope="col">
                  <span className="th-label">Kind</span>
                </th>
                <th scope="col">
                  <span className="th-label">Value</span>
                </th>
                <th scope="col">
                  <span className="th-label">Named by</span>
                </th>
                <th scope="col">
                  <span className="th-label">Last changed</span>
                </th>
                <th scope="col" className="actions">
                  <span className="visually-hidden">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {variables.data.map((variable) => (
                <tr key={variable.name}>
                  <td className="wrap">
                    <span className="mono">{variable.name}</span>
                    {variable.description && <div className="muted">{variable.description}</div>}
                  </td>
                  <td>{variable.kind}</td>
                  <td className="wrap">
                    <Value value={variable.value} />
                  </td>
                  <td className="wrap">
                    {variable.usedBy.length === 0 ? (
                      <span className="muted">Nothing</span>
                    ) : (
                      variable.usedBy.map((use) => (
                        <div key={`${use.dataSourceId ?? ''}/${use.transformationId ?? ''}/${use.validationNumber ?? ''}`}>
                          {use.dataSourceId !== null ? (
                            <>
                              A directory of{' '}
                              <Link className="mono" to={`/data-sources/sources/${encodeURIComponent(use.dataSourceId)}`}>
                                {use.dataSourceId}
                              </Link>
                            </>
                          ) : use.validationNumber === null ? (
                            <Link className="mono" to={pathOf(use.transformationId!)}>
                              {use.transformationId}
                            </Link>
                          ) : (
                            <>
                              <Link to={validationPathOf(use.transformationId!, use.validationNumber)}>
                                Validation {use.validationNumber}
                              </Link>{' '}
                              of <span className="mono">{use.transformationId}</span>
                            </>
                          )}
                        </div>
                      ))
                    )}
                  </td>
                  <td className="wrap">
                    {formatMoment(variable.changedAt)}
                    <div className="muted">by {variable.changedBy ?? 'someone unknown'}</div>
                  </td>
                  <td className="actions">
                    <button
                      type="button"
                      className="icon-button for-administrator"
                      aria-label={`Change variable ${variable.name}`}
                      title="Change"
                      onClick={() => setChanging(variable)}
                    >
                      <PencilIcon />
                    </button>
                    <button
                      type="button"
                      className="icon-button danger for-administrator"
                      aria-label={`Remove variable ${variable.name}`}
                      title={variable.usedBy.length > 0 ? 'A variable is removed once nothing names it' : 'Remove'}
                      disabled={variable.usedBy.length > 0}
                      onClick={() => setRemoving(variable)}
                    >
                      <TrashIcon />
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      <Changes />

      {creating && (
        <VariableDialog
          taken={variables.data.map((variable) => variable.name)}
          onClose={() => setCreating(false)}
          onDone={() => {
            setCreating(false)
            refresh()
          }}
        />
      )}

      {changing && (
        <VariableDialog
          variable={changing}
          taken={[]}
          onClose={() => setChanging(null)}
          onDone={() => {
            setChanging(null)
            refresh()
          }}
        />
      )}

      {removing && (
        <ConfirmChangeDialog
          title={`Remove variable ${removing.name}`}
          confirmLabel="Remove variable"
          danger
          whyIsKeptIn="the changes of the variable"
          preview={() => previewRemoveEnvironmentVariable(removing.name)}
          apply={(_, why) => removeEnvironmentVariable(removing.name, why)}
          onClose={() => setRemoving(null)}
          onDone={() => {
            setRemoving(null)
            refresh()
          }}
        >
          <p>
            The variable is no longer there for anything to read. What it was, and that it was removed, stays among
            the changes below, and a variable of the same name can be made again.
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}

interface VariableDialogProps {
  /** The variable that is changed, or nothing for one that is new. */
  variable?: EnvironmentVariable
  /** The names that are taken, which a new variable cannot have. */
  taken: string[]
  onClose: () => void
  onDone: () => void
}

/**
 * The form for a variable: its name, when it is new, its kind, its value, and what it is for.
 * What is asked for is shown as the change it makes before it is made, with room to say why.
 * The form stays open under that, so a value that is refused can be put right.
 */
function VariableDialog({ variable, taken, onClose, onDone }: VariableDialogProps) {
  const formId = useId()
  const [name, setName] = useState(variable?.name ?? '')
  const [kind, setKind] = useState<EnvironmentVariableKind>(variable?.kind ?? 'Text')
  const [value, setValue] = useState(variable?.value ?? '')
  const [description, setDescription] = useState(variable?.description ?? '')
  const [asked, setAsked] = useState<{ name: string; settings: EnvironmentVariableSettings } | null>(null)

  // A variable that SQL names keeps its kind: a view keeps the type of each of its columns.
  const isNamed = variable?.usedBy.some((use) => use.dataSourceId === null) ?? false
  const isNamedByASource = variable?.usedBy.some((use) => use.dataSourceId !== null) ?? false
  const wanted = name.trim()
  const isTaken = variable === undefined && taken.includes(wanted)
  const canBeNamed = namePattern.test(wanted) && wanted.length <= maxEnvironmentVariableNameLength
  const canReview = canBeNamed && !isTaken && (kind === 'Text' || value.trim() !== '')

  // Another kind of value is written another way, so what was typed for the last kind is let go.
  const choose = (next: EnvironmentVariableKind) => {
    setKind(next)
    setValue(next === 'Boolean' ? 'true' : '')
  }

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (canReview) {
      setAsked({
        name: wanted,
        settings: { kind, value, description: description.trim() === '' ? null : description.trim() },
      })
    }
  }

  return (
    <>
      <Dialog title={variable ? `Change variable ${variable.name}` : 'New variable'} onClose={onClose}>
        <form className="dialog-form" onSubmit={submit} noValidate>
          <div className="dialog-body">
            {variable === undefined && (
              <div className="field">
                <label htmlFor={`${formId}-name`}>Name</label>
                <input
                  id={`${formId}-name`}
                  type="text"
                  className="mono"
                  value={name}
                  maxLength={maxEnvironmentVariableNameLength}
                  autoComplete="off"
                  spellCheck={false}
                  autoFocus
                  aria-describedby={`${formId}-name-hint`}
                  onChange={(event) => setName(event.target.value)}
                />
                <p className="field-hint" id={`${formId}-name-hint`}>
                  Lower-case letters, digits, and underscores, after a letter, such as{' '}
                  <span className="mono">retention_days</span>. What reads the variable names it by this, so it cannot
                  be changed later.
                </p>
                {wanted !== '' && !canBeNamed && (
                  <p className="field-error" role="alert">
                    A name is lower-case letters, digits, and underscores, and starts with a letter.
                  </p>
                )}
                {isTaken && (
                  <p className="field-error" role="alert">
                    There is a variable of that name already.
                  </p>
                )}
              </div>
            )}

            <div className="field">
              <span className="field-label" id={`${formId}-kind`}>
                Kind of value
              </span>
              <div className="choice" role="group" aria-labelledby={`${formId}-kind`}>
                {environmentVariableKinds.map((each) => (
                  <button
                    key={each}
                    type="button"
                    aria-pressed={kind === each}
                    disabled={isNamed && kind !== each}
                    onClick={() => choose(each)}
                  >
                    {each}
                  </button>
                ))}
              </div>
              <p className="field-hint">
                {writtenAs[kind]}
                {isNamed && ' SQL names this variable, so it stays of this kind.'}
              </p>
            </div>

            {kind === 'Boolean' ? (
              <div className="field">
                <span className="field-label" id={`${formId}-value`}>
                  Value
                </span>
                <div className="choice" role="group" aria-labelledby={`${formId}-value`}>
                  <button type="button" aria-pressed={value === 'true'} onClick={() => setValue('true')}>
                    True
                  </button>
                  <button type="button" aria-pressed={value === 'false'} onClick={() => setValue('false')}>
                    False
                  </button>
                </div>
              </div>
            ) : (
              <div className="field">
                <label htmlFor={`${formId}-value`}>Value</label>
                <input
                  id={`${formId}-value`}
                  type={kind === 'Date' ? 'date' : 'text'}
                  className="mono"
                  inputMode={kind === 'Integer' ? 'numeric' : kind === 'Decimal' ? 'decimal' : undefined}
                  value={value}
                  maxLength={maxEnvironmentVariableValueLength}
                  autoComplete="off"
                  spellCheck={false}
                  onChange={(event) => setValue(event.target.value)}
                />
              </div>
            )}

            <div className="field">
              <label htmlFor={`${formId}-description`}>
                <span>Description</span>
                <span className="field-kind">Optional</span>
              </label>
              <textarea
                id={`${formId}-description`}
                rows={2}
                maxLength={maxDescriptionLength}
                placeholder="What the variable is for."
                value={description}
                onChange={(event) => setDescription(event.target.value)}
              />
            </div>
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

      {asked && (
        <ConfirmChangeDialog
          title={variable ? `Change variable ${asked.name}` : `Make variable ${asked.name}`}
          confirmLabel={variable ? 'Change variable' : 'Make variable'}
          whyIsKeptIn="the changes of the variable"
          preview={() => previewSetEnvironmentVariable(asked.name, asked.settings)}
          apply={(_, why) => setEnvironmentVariable(asked.name, asked.settings, why)}
          onClose={() => setAsked(null)}
          onDone={() => {
            setAsked(null)
            onDone()
          }}
        >
          <p>
            {variable ? 'The variable is given' : 'The variable is made with'} the {asked.settings.kind.toLowerCase()}{' '}
            value <Value value={asked.settings.value} />. What it {variable ? 'was' : 'is'} is kept among its changes,
            with who made this one and when.
          </p>
          {isNamed && (
            <p>
              The views of what names it are made again with the value, as the steps below show. A table that was
              loaded before keeps its rows until it is refreshed, and says on its page which value they were loaded
              with.
            </p>
          )}
          {isNamedByASource && (
            <p>
              A data source of files that names it in a directory reads the directory the value gives from then on.
              What it holds stays as it is until it is loaded again.
            </p>
          )}
        </ConfirmChangeDialog>
      )}
    </>
  )
}

/** What a change did, in a few words. */
function whatChanged(change: EnvironmentVariableChange, before: EnvironmentVariableChange | undefined) {
  if (change.isRemoved) {
    return 'Removed'
  }

  if (before === undefined || before.isRemoved) {
    return before === undefined ? 'Made' : 'Made again'
  }

  const parts = [
    before.kind !== change.kind ? 'kind' : null,
    before.value !== change.value ? 'value' : null,
    before.description !== change.description ? 'description' : null,
  ].filter((part) => part !== null)
  return `Changed its ${parts.join(' and ')}`
}

/**
 * Every change to every variable, the latest first: what each was given, or that it was
 * removed, with who made the change, when, and why. Nothing is shown until there is one.
 */
function Changes() {
  const changes = useQuery({
    queryKey: administrationKeys.environmentVariableChanges,
    queryFn: getEnvironmentVariableChanges,
  })

  if (changes.isPending || (changes.isSuccess && changes.data.length === 0)) {
    return null
  }

  if (changes.isError) {
    return <ErrorNote error={changes.error} onRetry={() => changes.refetch()} />
  }

  // The change before each one, of the same variable, says what the change changed.
  const beforeOf = (change: EnvironmentVariableChange) =>
    changes.data.find((each) => each.name === change.name && each.revision === change.revision - 1)

  return (
    <>
      <header className="connections-head">
        <h3>Changes</h3>
      </header>
      <div className="panel">
        <table className="grid plain definition connections" aria-label="Changes to environment variables">
          <thead>
            <tr>
              <th scope="col">
                <span className="th-label">When</span>
              </th>
              <th scope="col">
                <span className="th-label">Variable</span>
              </th>
              <th scope="col">
                <span className="th-label">What was done</span>
              </th>
              <th scope="col">
                <span className="th-label">Left as</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {changes.data.map((change) => (
              <tr key={`${change.name}/${change.revision}`}>
                <td className="wrap">
                  <time dateTime={change.changedAt} title={change.changedAt}>
                    {formatMoment(change.changedAt)}
                  </time>
                  <div className="muted">by {change.changedBy ?? 'someone unknown'}</div>
                </td>
                <td className="mono">{change.name}</td>
                <td className="wrap">
                  {whatChanged(change, beforeOf(change))}
                  {change.comment !== null && <div className="muted">Why: {change.comment}</div>}
                </td>
                <td className="wrap">
                  {change.isRemoved || change.value === null ? (
                    <span className="muted">Nothing</span>
                  ) : (
                    <>
                      <Value value={change.value} /> <span className="muted">({change.kind})</span>
                    </>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </>
  )
}
