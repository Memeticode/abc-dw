import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Fragment, useId, useMemo, useState, type FormEvent } from 'react'
import { Link } from 'react-router'
import {
  changeRefreshSchedule,
  createRefreshSchedule,
  getRefreshSchedule,
  getRefreshScheduleTimes,
  listRefreshSchedules,
  previewChangeRefreshSchedule,
  previewCreateRefreshSchedule,
  previewRemoveRefreshSchedule,
  refreshScheduleKeys,
  removeRefreshSchedule,
  type RefreshSchedule,
  type RefreshScheduleDraft,
  type RefreshScheduleMoment,
} from '../../api/refreshSchedules'
import { listTransformations, transformationKeys, type RefreshType } from '../../api/transformations'
import { Combobox } from '../../components/Combobox'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { Dialog } from '../../components/Dialog'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { ChevronRightIcon, PencilIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { ManyPicker } from '../../components/ManyPicker'
import { useDebounced } from '../../components/useDebounced'
import { useAllowed, useUser } from '../../shell/session'
import { formatMoment } from '../referenceData/values'
import { RefreshTabs } from './RefreshTabs'
import { changeSays, momentIn, outcomeSays, refreshesText } from './scheduleText'

/**
 * The schedules of refreshes: what is refreshed by itself, and when. Each says when it is
 * due as a cron expression and in words, when it is next due, who owns it, and what came of
 * the latest moment it was due, and opens to its next moments, what came of the latest ones,
 * and what was done to it. An engineer creates, changes, and removes them, and whoever saves
 * one becomes its owner: the runs it starts are started as theirs.
 */
export function RefreshSchedules() {
  const queryClient = useQueryClient()
  const allowed = useAllowed()
  const [opened, setOpened] = useState<ReadonlySet<string>>(new Set())
  const [editing, setEditing] = useState<RefreshSchedule | 'new' | null>(null)
  const [removing, setRemoving] = useState<RefreshSchedule | null>(null)
  const list = useQuery({
    queryKey: refreshScheduleKeys.all,
    queryFn: listRefreshSchedules,
    // What came of a moment, and when the next one is, changes by itself as time goes by.
    refetchInterval: 30_000,
  })

  const toggle = (id: string) =>
    setOpened((was) => {
      const now = new Set(was)
      if (!now.delete(id)) now.add(id)
      return now
    })

  // A schedule that was saved or removed is read again, with what is open of it.
  const refresh = () => void queryClient.invalidateQueries({ queryKey: refreshScheduleKeys.all })
  const columns = allowed.change ? 9 : 8

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <div className="detail-title">
            <h2>Refresh schedules</h2>
          </div>
          <p className="muted">
            A schedule starts a refresh by itself each time it is due, as whoever saved it last. A run waits for a
            refresh that is going on, and is skipped when its next moment comes first.
          </p>
        </div>
        <div className="refresh-controls">
          <button type="button" className="button primary for-change" onClick={() => setEditing('new')}>
            <PlusIcon />
            New schedule
          </button>
        </div>
      </header>
      <RefreshTabs />

      {list.isPending ? (
        <Loading label="Loading the schedules…" />
      ) : list.isError ? (
        <div className="pad">
          <ErrorNote error={list.error} onRetry={() => list.refetch()} />
        </div>
      ) : (
        <div className="detail-body">
          {!list.data.hostStartsSchedules && (
            <div className="note warning" role="status">
              <p>
                This host starts no refresh for a schedule: it was told not to, with the setting{' '}
                <span className="mono">AbcDw:Schedules:Enabled</span>. The schedules are kept, and nothing comes of them
                here.
              </p>
            </div>
          )}
          {list.data.schedules.length === 0 ? (
            <EmptyState title="Nothing is scheduled yet">
              A schedule refreshes everything, or the transformations it names, each time it is due.
            </EmptyState>
          ) : (
            <div className="panel">
              <table className="grid plain runs schedules">
                <thead>
                  <tr>
                    <th scope="col" className="expander"><span className="visually-hidden">More of it</span></th>
                    <th scope="col"><span className="th-label">Schedule</span></th>
                    <th scope="col"><span className="th-label">Due</span></th>
                    <th scope="col"><span className="th-label">Refreshes</span></th>
                    <th scope="col"><span className="th-label">Next due</span></th>
                    <th scope="col"><span className="th-label">Latest</span></th>
                    <th scope="col"><span className="th-label">Owner</span></th>
                    <th scope="col"><span className="th-label">State</span></th>
                    {allowed.change && (
                      <th scope="col" className="actions"><span className="visually-hidden">Actions</span></th>
                    )}
                  </tr>
                </thead>
                <tbody>
                  {list.data.schedules.map((schedule) => {
                    const open = opened.has(schedule.id)
                    const moreId = `schedule-${schedule.id}-more`
                    return (
                      <Fragment key={schedule.id}>
                        <tr className={open ? 'opened' : undefined}>
                          <td className="expander">
                            <button
                              type="button"
                              className={open ? 'tree-toggle open' : 'tree-toggle'}
                              aria-expanded={open}
                              aria-controls={moreId}
                              aria-label={`More of schedule ${schedule.id}`}
                              onClick={() => toggle(schedule.id)}
                            >
                              <ChevronRightIcon />
                            </button>
                          </td>
                          <td>
                            <span className="mono">{schedule.id}</span>
                            {schedule.description !== null && <div className="muted">{schedule.description}</div>}
                          </td>
                          <td>
                            {schedule.says ?? <span className="badge danger">Cannot be read</span>}
                            <div className="muted">
                              <span className="mono">{schedule.cron}</span>
                              {schedule.problem !== null && <> · {schedule.problem}</>}
                            </div>
                          </td>
                          <td>{refreshesText(schedule)}</td>
                          <td>
                            {schedule.nextDueAt === null ? (
                              <span className="muted">–</span>
                            ) : (
                              <span title={`${formatMoment(schedule.nextDueAt)} in your own time`}>
                                {momentIn(schedule.nextDueAt, schedule.timeZone)}
                              </span>
                            )}
                          </td>
                          <td>
                            {schedule.latestMoment === null ? (
                              <span className="muted">Not due yet</span>
                            ) : (
                              <MomentOutcome moment={schedule.latestMoment} timeZone={schedule.timeZone} withMoment />
                            )}
                          </td>
                          <td>{schedule.owner ?? '–'}</td>
                          <td>
                            {schedule.isEnabled ? <span className="badge ok">On</span> : <span className="badge">Off</span>}
                          </td>
                          {allowed.change && (
                            <td className="actions">
                              <button
                                type="button"
                                className="icon-button"
                                aria-label={`Change schedule ${schedule.id}`}
                                title="Change"
                                onClick={() => setEditing(schedule)}
                              >
                                <PencilIcon />
                              </button>
                              <button
                                type="button"
                                className="icon-button danger"
                                aria-label={`Remove schedule ${schedule.id}`}
                                title="Remove"
                                onClick={() => setRemoving(schedule)}
                              >
                                <TrashIcon />
                              </button>
                            </td>
                          )}
                        </tr>
                        {open && (
                          <tr id={moreId} className="run-children">
                            <td colSpan={columns}>
                              <ScheduleMore id={schedule.id} />
                            </td>
                          </tr>
                        )}
                      </Fragment>
                    )
                  })}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}

      {editing !== null && (
        <ScheduleDialog
          existing={editing === 'new' ? undefined : editing}
          taken={list.data?.schedules.map((schedule) => schedule.id) ?? []}
          onClose={() => setEditing(null)}
          onDone={() => {
            setEditing(null)
            refresh()
          }}
        />
      )}

      {removing && (
        <ConfirmChangeDialog
          title={`Remove schedule ${removing.id}`}
          confirmLabel="Remove schedule"
          danger
          preview={() => previewRemoveRefreshSchedule(removing.id)}
          apply={() => removeRefreshSchedule(removing.id)}
          onClose={() => setRemoving(null)}
          onDone={() => {
            setRemoving(null)
            refresh()
          }}
        >
          <p>
            Nothing is refreshed by <span className="mono">{removing.id}</span> any more. The record of what was done to
            it, and of what came of the moments it was due, goes with it. The runs it started stay. To stop it for a
            while, change it and switch it off.
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}

/** What came of a moment a schedule was due: in a word, with the run that was started and why none was. */
function MomentOutcome({ moment, timeZone, withMoment = false }: { moment: RefreshScheduleMoment; timeZone: string; withMoment?: boolean }) {
  const says = outcomeSays[moment.outcome]
  return (
    <>
      <span className={`badge ${says.look}`}>{says.label}</span>
      {moment.runId !== null && (
        <>
          {' '}
          <Link to={`/data-transformation/runs/${moment.runId}`}>the run</Link>
        </>
      )}
      {withMoment && <div className="muted">due {momentIn(moment.dueAt, timeZone)}</div>}
      {moment.note !== null && <div className="muted">{moment.note}</div>}
    </>
  )
}

/** What a schedule opens to: the next moments it is due at, what came of the latest ones, and what was done to it. */
function ScheduleMore({ id }: { id: string }) {
  const detail = useQuery({ queryKey: refreshScheduleKeys.one(id), queryFn: () => getRefreshSchedule(id), refetchInterval: 30_000 })
  if (detail.isPending) {
    return <Loading label="Loading the schedule…" />
  }

  if (detail.isError) {
    return <ErrorNote error={detail.error} onRetry={() => detail.refetch()} />
  }

  const { schedule, nextDueAt, moments, changes } = detail.data
  return (
    <div className="schedule-more">
      <section aria-label={`When schedule ${id} is next due`}>
        <h3>Next due</h3>
        {nextDueAt.length === 0 ? (
          <p className="muted">{schedule.isEnabled ? 'It cannot be said when.' : 'It is switched off, so it is never due.'}</p>
        ) : (
          <ol className="schedule-times">
            {nextDueAt.map((moment) => (
              <li key={moment} title={`${formatMoment(moment)} in your own time`}>
                {momentIn(moment, schedule.timeZone)}
              </li>
            ))}
          </ol>
        )}
        <p className="muted">In the time of {schedule.timeZone}.</p>
      </section>

      <section aria-label={`What came of the moments schedule ${id} was due`}>
        <h3>What came of it</h3>
        {moments.length === 0 ? (
          <p className="muted">It has not been due since it was last saved.</p>
        ) : (
          <table className="grid plain definition">
            <thead>
              <tr>
                <th scope="col"><span className="th-label">Due</span></th>
                <th scope="col"><span className="th-label">Outcome</span></th>
              </tr>
            </thead>
            <tbody>
              {moments.map((moment) => (
                <tr key={moment.dueAt}>
                  <td title={`${formatMoment(moment.dueAt)} in your own time`}>{momentIn(moment.dueAt, schedule.timeZone)}</td>
                  <td className="wrap">
                    <MomentOutcome moment={moment} timeZone={schedule.timeZone} />
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>

      <section aria-label={`What was done to schedule ${id}`}>
        <h3>History</h3>
        <ol className="timeline">
          {changes.map((change, at) => (
            <li key={change.sequence}>
              <div className="timeline-head">
                <span className="badge">{change.kind}</span> <span className="muted">{formatMoment(change.changedAt)}</span>{' '}
                by {change.changedBy ?? 'someone unknown'}
              </div>
              <ul>
                {changeSays(change, changes[at + 1]).map((said) => (
                  <li key={said}>{said}</li>
                ))}
              </ul>
              {change.comment !== null && <p className="timeline-comment">{change.comment}</p>}
            </li>
          ))}
        </ol>
      </section>
    </div>
  )
}

/** Expressions that are wanted often, which fill the field in to be changed from there. */
const presets = [
  ['Every day at 06:00', '0 6 * * *'],
  ['Weekdays at 06:00', '0 6 * * MON-FRI'],
  ['Every hour', '0 * * * *'],
  ['Every 15 minutes', '*/15 * * * *'],
] as const

/** The time zones a schedule can be in, as the tz database calls them, with UTC first. */
const timeZones = ['UTC', ...Intl.supportedValuesOf('timeZone').filter((zone) => zone !== 'UTC')]

const maxIdLength = 63

interface ScheduleDialogProps {
  /** The schedule to change, or nothing for one that is created. */
  existing?: RefreshSchedule
  /** The IDs that are taken, which a new schedule cannot have. */
  taken: string[]
  onClose: () => void
  onDone: () => void
}

/**
 * The form that creates a schedule or changes one: what it refreshes, when it is due as a
 * cron expression, which the server says back in words and as its next moments while it is
 * typed, and the time zone the expression is in. Saving it shows what that does first, asks
 * why, and makes whoever saves it its owner.
 */
function ScheduleDialog({ existing, taken, onClose, onDone }: ScheduleDialogProps) {
  const formId = useId()
  const me = useUser().name
  const [id, setId] = useState(existing?.id ?? '')
  const [description, setDescription] = useState(existing?.description ?? '')
  const [all, setAll] = useState(existing?.all ?? true)
  const [chosen, setChosen] = useState<string[]>(existing?.transformationIds ?? [])
  const [withUpstream, setWithUpstream] = useState(existing?.withUpstream ?? false)
  const [withDownstream, setWithDownstream] = useState(existing?.withDownstream ?? false)
  const [cron, setCron] = useState(existing?.cron ?? '0 6 * * *')
  const [timeZone, setTimeZone] = useState(existing?.timeZone ?? (Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'))
  const [isEnabled, setIsEnabled] = useState(existing?.isEnabled ?? true)
  const [type, setType] = useState<RefreshType>(existing?.type ?? 'Incremental')
  const [confirming, setConfirming] = useState(false)

  const transformations = useQuery({ queryKey: transformationKeys.all, queryFn: listTransformations })
  const pickable = useMemo(
    () => (transformations.data ?? []).map((each) => ({ value: each.id, label: each.id, detail: each.name ?? undefined })),
    [transformations.data],
  )

  // A zone that a schedule is in already is offered, also when this browser does not list it.
  const zones = useMemo(
    () => [...new Set([timeZone, ...timeZones])].map((zone) => ({ value: zone, label: zone })),
    [timeZone],
  )

  // The server says the expression back once the typing has paused, so that not every key asks it.
  const settled = useDebounced(cron.trim(), 300)
  const times = useQuery({
    queryKey: refreshScheduleKeys.times(settled, timeZone),
    queryFn: () => getRefreshScheduleTimes(settled, timeZone),
    enabled: settled !== '',
    retry: false,
    staleTime: 60_000,
  })
  const isRead = times.isSuccess && settled === cron.trim()

  const idIsTaken = existing === undefined && taken.includes(id.trim())
  const idIsOne = /^[a-z_][a-z0-9_]*$/.test(id.trim()) && id.trim().length <= maxIdLength
  const ready = (existing !== undefined || (idIsOne && !idIsTaken)) && isRead && (all || chosen.length > 0)
  const draft: RefreshScheduleDraft = {
    id: existing?.id ?? id.trim(),
    description: description.trim() === '' ? null : description.trim(),
    cron: cron.trim(),
    timeZone,
    all,
    transformationIds: all ? [] : chosen,
    withUpstream: !all && withUpstream,
    withDownstream: !all && withDownstream,
    isEnabled,
    type,
  }

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (ready) {
      setConfirming(true)
    }
  }

  if (confirming) {
    return (
      <ConfirmChangeDialog
        title={existing ? `Change schedule ${draft.id}` : `Create schedule ${draft.id}`}
        confirmLabel={existing ? 'Change schedule' : 'Create schedule'}
        whyIsKeptIn="the history of the schedule"
        preview={() => (existing ? previewChangeRefreshSchedule(draft) : previewCreateRefreshSchedule(draft))}
        apply={(_, why) => (existing ? changeRefreshSchedule(draft, why) : createRefreshSchedule(draft, why))}
        onClose={() => setConfirming(false)}
        onDone={onDone}
      >
        <p>
          Due <strong>{times.data?.says}</strong>, it refreshes <strong>{refreshesText(draft).toLowerCase()}</strong>
          {draft.isEnabled ? '' : ', once it is switched on'}.
        </p>
        <p>
          You become its owner: its runs are started as <span className="mono">{me}</span>, for as long as you may
          refresh.
          {existing && existing.owner !== null && existing.owner !== me && (
            <>
              {' '}
              It is <span className="mono">{existing.owner}</span>'s now.
            </>
          )}
        </p>
      </ConfirmChangeDialog>
    )
  }

  return (
    <Dialog title={existing ? `Change schedule ${existing.id}` : 'New schedule'} wide onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          {existing === undefined && (
            <div className="field">
              <label htmlFor={`${formId}-id`}>ID</label>
              <input
                id={`${formId}-id`}
                type="text"
                className="mono"
                value={id}
                maxLength={maxIdLength}
                autoFocus
                autoComplete="off"
                autoCapitalize="none"
                spellCheck={false}
                aria-describedby={`${formId}-id-hint`}
                onChange={(event) => setId(event.target.value)}
              />
              <p className="field-hint" id={`${formId}-id-hint`}>
                Lower-case letters, digits, and underscores, such as <span className="mono">every_morning</span>. The
                runs it starts name it, so it cannot be changed later.
              </p>
              {idIsTaken && <p className="field-error">There is a schedule of that ID already.</p>}
              {id.trim() !== '' && !idIsOne && <p className="field-error">That is no ID a schedule can have.</p>}
            </div>
          )}
          <div className="field">
            <label htmlFor={`${formId}-description`}>
              <span>Description</span>
              <span className="field-kind">Optional</span>
            </label>
            <input
              id={`${formId}-description`}
              type="text"
              value={description}
              autoComplete="off"
              onChange={(event) => setDescription(event.target.value)}
            />
          </div>

          <fieldset className="schedule-what">
            <legend>Refreshes</legend>
            <label className="check-field">
              <input type="radio" name={`${formId}-what`} checked={all} onChange={() => setAll(true)} />
              <span>Every transformation</span>
            </label>
            <label className="check-field">
              <input type="radio" name={`${formId}-what`} checked={!all} onChange={() => setAll(false)} />
              <span>The transformations chosen here</span>
            </label>
            {!all && (
              <div className="schedule-chosen">
                <ManyPicker
                  id={`${formId}-transformations`}
                  options={pickable}
                  values={chosen}
                  onChange={setChosen}
                  label="The transformations it refreshes"
                  placeholder="Add a transformation"
                  nothingFound="No transformation has that in its name."
                />
                <label className="check-field">
                  <input type="checkbox" checked={withUpstream} onChange={(event) => setWithUpstream(event.target.checked)} />
                  <span>Before them, every transformation they read</span>
                </label>
                <label className="check-field">
                  <input type="checkbox" checked={withDownstream} onChange={(event) => setWithDownstream(event.target.checked)} />
                  <span>After them, every transformation that reads them</span>
                </label>
              </div>
            )}
          </fieldset>

          <fieldset className="schedule-what">
            <legend>Type</legend>
            <label className="check-field">
              <input type="radio" name={`${formId}-type`} checked={type === 'Incremental'} onChange={() => setType('Incremental')} />
              <span>
                Incremental{' '}
                <span className="muted">
                  · adds and changes the rows the incremental SQL of a transformation lets through, and reloads a
                  transformation that has none
                </span>
              </span>
            </label>
            <label className="check-field">
              <input type="radio" name={`${formId}-type`} checked={type === 'Reload'} onChange={() => setType('Reload')} />
              <span>
                Reload <span className="muted">· brings each table to exactly what its SQL returns, rows that left deleted</span>
              </span>
            </label>
          </fieldset>

          <div className="field">
            <label htmlFor={`${formId}-cron`}>When it is due</label>
            <input
              id={`${formId}-cron`}
              type="text"
              className="mono"
              value={cron}
              maxLength={200}
              autoComplete="off"
              spellCheck={false}
              aria-describedby={`${formId}-cron-hint ${formId}-cron-says`}
              onChange={(event) => setCron(event.target.value)}
            />
            <div className="schedule-presets" role="group" aria-label="Expressions to start from">
              {presets.map(([label, expression]) => (
                <button key={expression} type="button" className="button small" onClick={() => setCron(expression)}>
                  {label}
                </button>
              ))}
            </div>
            <p className="field-hint" id={`${formId}-cron-hint`}>
              A cron expression of five fields: minute, hour, day of the month, month, and day of the week. Each is{' '}
              <span className="mono">*</span>, a value, a range such as <span className="mono">8-17</span>, a step such
              as <span className="mono">*/15</span>, or several of those with commas.
            </p>
            <div className="schedule-says" id={`${formId}-cron-says`} aria-live="polite">
              {cron.trim() === '' ? (
                <p className="field-error">An expression says when it is due.</p>
              ) : times.isError && settled === cron.trim() ? (
                <p className="field-error">{times.error.message}</p>
              ) : isRead ? (
                <>
                  <p>
                    <strong>{times.data.says}</strong>
                  </p>
                  <p className="muted">
                    Next: {times.data.nextDueAt.slice(0, 3).map((moment) => momentIn(moment, timeZone)).join(' · ')}
                  </p>
                </>
              ) : (
                <p className="muted">Reading it…</p>
              )}
            </div>
          </div>

          <div className="field">
            <label htmlFor={`${formId}-zone`}>Time zone</label>
            <Combobox
              id={`${formId}-zone`}
              options={zones}
              value={timeZone}
              onChange={setTimeZone}
              nothingFound="No time zone has that in its name."
              describedBy={`${formId}-zone-hint`}
            />
            <p className="field-hint" id={`${formId}-zone-hint`}>
              The time of day and the days are this zone's, so six in the morning stays six in the morning when its
              clocks are changed. Type a part of its name, such as <span className="mono">Oslo</span>.
            </p>
          </div>

          <div className="field">
            <label className="check-field" htmlFor={`${formId}-enabled`}>
              <input id={`${formId}-enabled`} type="checkbox" checked={isEnabled} onChange={(event) => setIsEnabled(event.target.checked)} />
              <span>Switched on</span>
            </label>
            <p className="field-hint">One that is switched off is kept, and is never due. Switched on again, it is not due for what it missed.</p>
          </div>
        </div>
        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={!ready}>
            {existing ? 'Change schedule…' : 'Create schedule…'}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
