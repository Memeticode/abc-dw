import { useQuery } from '@tanstack/react-query'
import { useMemo, useState } from 'react'
import { Link } from 'react-router'
import type { Transformation } from '../../api/transformations'
import {
  listValidationChanges,
  listValidations,
  validationKeys,
  type ValidationChange,
  type ValidationChangeKind,
  type ValidationListItem,
} from '../../api/validations'
import { ErrorNote, Loading } from '../../components/Feedback'
import { diffText } from '../../components/textDiff'
import { listed } from './changeText'
import { validationPathOf } from './paths'
import { when } from './runText'
import { LevelBadge, SeverityBadge } from './ValidationBadges'

/** When something was last done to a validation: when it was removed, or else when it was last changed. */
const lastDone = (validation: ValidationListItem) => validation.removedAt ?? validation.changedAt

/**
 * What was done to the validations of a transformation: one group for each validation it
 * has or had, the one something was done to last first, and in it every time the validation
 * was added, changed, or removed, the latest first. A group is read when it is opened.
 */
export function ValidationHistory({ transformation }: { transformation: Transformation }) {
  const { id } = transformation
  const validations = useQuery({
    queryKey: validationKeys.history(id),
    queryFn: () => listValidations(id, true),
  })

  if (validations.isPending) {
    return <Loading label="Loading its validations…" />
  }

  if (validations.isError) {
    return <ErrorNote error={validations.error} onRetry={() => validations.refetch()} />
  }

  const groups = [...validations.data.items].sort((one, other) => lastDone(other).localeCompare(lastDone(one)))
  if (groups.length === 0) {
    return <p className="muted">It has no validations and never had one, so nothing was done to any.</p>
  }

  return (
    <>
      <p className="field-hint">
        Each time a validation is added, changed, or removed is kept, with who did it and why when that was said.
        A change to the name, the description, or the severity is kept as a change to the SQL is, and only a change
        to the SQL makes a revision. Saving a validation as it already is keeps nothing.
      </p>
      {groups.map((validation) => (
        <Group key={validation.number} transformationId={id} validation={validation} />
      ))}
    </>
  )
}

/** One validation, with what was done to it under a line that says which it is and when something was last done. */
function Group({ transformationId, validation }: { transformationId: string; validation: ValidationListItem }) {
  // What was done is asked for once the group is opened, and kept while it is folded again.
  const [opened, setOpened] = useState(false)
  const removed = validation.removedAt !== null

  return (
    <details
      className="panel revision"
      onToggle={(event) => {
        if (event.currentTarget.open) {
          setOpened(true)
        }
      }}
    >
      <summary>
        <span className="revision-title">
          <strong>
            {validation.number} · {validation.name}
          </strong>
          <LevelBadge level={validation.level} />
          {removed ? <span className="badge event-deleted">Removed</span> : <SeverityBadge severity={validation.severity} />}
        </span>
        <span className="muted">
          {removed ? `removed ${when(validation.removedAt)}` : `last changed ${when(validation.changedAt)}`}
        </span>
      </summary>
      <div className="revision-body">
        {opened && <Changes transformationId={transformationId} validation={validation} />}
      </div>
    </details>
  )
}

function Changes({ transformationId, validation }: { transformationId: string; validation: ValidationListItem }) {
  const changes = useQuery({
    queryKey: validationKeys.changes(transformationId, validation.number),
    queryFn: () => listValidationChanges(transformationId, validation.number),
  })

  if (changes.isPending) {
    return <Loading label="Loading what was done to it…" />
  }

  if (changes.isError) {
    return <ErrorNote error={changes.error} onRetry={() => changes.refetch()} />
  }

  return (
    <>
      <p className="change-log-link">
        <Link to={validationPathOf(transformationId, validation.number)}>
          {validation.removedAt === null ? 'Open the validation' : 'Open what is kept of the validation'}
        </Link>
      </p>
      <ol className="timeline">
        {changes.data.map((change, index) => (
          // The list is the latest first, so the entry before one comes after it.
          <li key={change.sequence}>
            <Entry change={change} before={changes.data[index + 1] ?? null} />
          </li>
        ))}
      </ol>
    </>
  )
}

const kindLabels: Record<ValidationChangeKind, string> = {
  Existing: 'Already there',
  Added: 'Added',
  Changed: 'Changed',
  Removed: 'Removed',
}

const kindClasses: Record<ValidationChangeKind, string> = {
  Existing: '',
  Added: 'event-created',
  Changed: 'event-updated',
  Removed: 'event-deleted',
}

/** What of a validation an entry can differ in from the entry before it, as it is said in a sentence. */
function differences(change: ValidationChange, before: ValidationChange): string[] {
  return [
    change.name !== before.name ? 'the name' : '',
    change.description !== before.description ? 'the description' : '',
    change.severity !== before.severity ? 'the severity' : '',
    change.sql !== before.sql ? 'the SQL' : '',
  ].filter((each) => each !== '')
}

interface EntryProps {
  change: ValidationChange
  /** The entry before it, or null for the first. */
  before: ValidationChange | null
}

/**
 * One time something was done to a validation: what, when, by whom, and why, and then what
 * it did. A change shows what it changed, set against the entry before it. The first entry
 * shows the validation as it was then, whole.
 */
function Entry({ change, before }: EntryProps) {
  const changed = change.kind === 'Changed' && before !== null ? differences(change, before) : []

  // An entry that brought SQL of its own says which revision that is. One that left the SQL alone made none.
  const madeRevision = change.kind !== 'Removed' && (before === null || change.sql !== before.sql)

  return (
    <>
      <div className="timeline-head">
        <span className={`badge ${kindClasses[change.kind]}`}>{kindLabels[change.kind]}</span>
        {changed.length > 0 && <span>{listed(changed)}</span>}
        {madeRevision && <span className="badge">Revision {change.revision}</span>}
        <time dateTime={change.changedAt} title={change.changedAt}>
          {when(change.changedAt)}
        </time>
        <span className="muted">by {change.changedBy ?? 'someone unknown'}</span>
      </div>
      {change.comment && <p className="timeline-comment">{change.comment}</p>}

      {change.kind === 'Removed' ? (
        <p className="muted">Its view was dropped, and it is no longer checked or counted.</p>
      ) : change.kind === 'Changed' && before !== null ? (
        <WhatChanged change={change} before={before} />
      ) : (
        <>
          {change.kind === 'Existing' && (
            <p className="muted">
              It was added before changes were kept, so what was done to it until then is not known. This is what it was
              when it was last changed.
            </p>
          )}
          {change.kind === 'Changed' && <p className="muted">The validation after this change:</p>}
          <dl className="values">
            <div>
              <dt>Name</dt>
              <dd>{change.name}</dd>
            </div>
            <div>
              <dt>Severity</dt>
              <dd>{change.severity}</dd>
            </div>
            {change.description !== null && (
              <div>
                <dt>Description</dt>
                <dd>{change.description}</dd>
              </div>
            )}
          </dl>
          <h4>SQL</h4>
          <pre className="sql-text">{change.sql}</pre>
        </>
      )}
    </>
  )
}

/** What a change did to a validation: each thing that differs from the entry before, as it was and as it is. */
function WhatChanged({ change, before }: { change: ValidationChange; before: ValidationChange }) {
  // The SQL is set against what it was to begin with, since what changed is what the entry is about.
  const [comparing, setComparing] = useState(true)
  const sqlChanged = change.sql !== before.sql
  const parts = useMemo(
    () => (sqlChanged && comparing ? diffText(before.sql, change.sql) : null),
    [sqlChanged, comparing, before.sql, change.sql],
  )
  const fields = [
    { label: 'Name', was: before.name, is: change.name },
    { label: 'Description', was: before.description, is: change.description },
    { label: 'Severity', was: before.severity, is: change.severity },
  ].filter((field) => field.was !== field.is)

  if (fields.length === 0 && !sqlChanged) {
    return <p className="muted">Nothing of it was changed.</p>
  }

  return (
    <>
      {fields.length > 0 && (
        <dl className="values">
          {fields.map((field) => (
            <div key={field.label}>
              <dt>{field.label}</dt>
              <dd>
                <span className={`old${field.was === null ? ' null' : ''}`}>{field.was ?? 'none'}</span>
                <span aria-label="changed to"> → </span>
                <span className={field.is === null ? 'null' : undefined}>{field.is ?? 'none'}</span>
              </dd>
            </div>
          ))}
        </dl>
      )}

      {sqlChanged && (
        <>
          <div className="revision-heading">
            <h4>SQL</h4>
            <label className="revision-compare">
              <input type="checkbox" checked={comparing} onChange={(event) => setComparing(event.target.checked)} />
              Compare with revision {before.revision}
            </label>
          </div>
          {parts === null ? (
            <pre className="sql-text">{change.sql}</pre>
          ) : (
            <>
              <pre className="sql-text sql-diff">
                {parts.map((part, index) =>
                  part.kind === 'same' ? (
                    part.text
                  ) : part.kind === 'removed' ? (
                    <del key={index}>{part.text}</del>
                  ) : (
                    <ins key={index}>{part.text}</ins>
                  ),
                )}
              </pre>
              <p className="field-hint">
                <del className="sql-diff-key">Struck through</del> was in revision {before.revision} and is gone.{' '}
                <ins className="sql-diff-key">Underlined</ins> is new in revision {change.revision}.
              </p>
            </>
          )}
        </>
      )}
    </>
  )
}
