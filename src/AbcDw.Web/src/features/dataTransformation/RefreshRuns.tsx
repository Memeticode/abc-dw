import { useQuery } from '@tanstack/react-query'
import { Fragment, useState } from 'react'
import { Link } from 'react-router'
import { isUnderWay, listRuns, transformationKeys, type RefreshExecution, type RefreshRun } from '../../api/transformations'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { ChevronRightIcon } from '../../components/icons'
import { Pager } from '../../components/Pager'
import { ExecutionsTable } from './ExecutionsTable'
import { RefreshControls } from './RefreshControls'
import { RefreshTabs } from './RefreshTabs'
import { StatusBadge } from './StatusBadge'
import { coverageText, loadText, reloadReasonText, rowCount, scopeText, took, when } from './runText'
import { ValidationStatusBadge } from './ValidationBadges'
import { summaryOfExecution } from './validationText'

/**
 * How many of a run's transformations ended each way, in words, and how many of them the
 * validations found invalid or with warnings once their rows were published.
 */
function outcome(run: RefreshRun): string {
  const count = (status: string) => run.executions.filter((execution) => execution.status === status).length
  const found = (status: string) => run.executions.filter((execution) => execution.validationStatus === status).length
  const parts = [
    [count('Succeeded'), 'succeeded'],
    [count('Failed'), 'failed'],
    [count('Skipped'), 'skipped'],
    [count('Cancelled'), 'cancelled'],
    [count('Interrupted'), 'interrupted'],
    [count('Running') + count('Pending'), 'to go'],
    [found('Invalid'), 'invalid'],
    [found('Warnings'), 'with warnings'],
  ] as const
  const said = parts.filter(([n]) => n > 0).map(([n, word]) => `${n} ${word}`)
  return said.length === 0 ? 'Nothing to refresh' : said.join(', ')
}

/**
 * What a run of one transformation did to its table, in the run's own row: how many rows it
 * held before and after and what the load did, or, when it did not succeed, what it still
 * holds and why.
 */
function SingleOutcome({ execution }: { execution: RefreshExecution }) {
  if (isUnderWay(execution.status)) return '–'

  if (execution.rowsAfter !== null) {
    // One that reloaded in an incremental run says so, since the run's type says what was asked.
    const reloaded = execution.reloadReason === null ? '' : `reloaded, ${reloadReasonText[execution.reloadReason].short}`
    const done = [loadText(execution), reloaded].filter((part) => part !== '')
    const validations = summaryOfExecution(execution)
    return (
      <>
        {rowCount(execution.rowsBefore)} <span aria-hidden="true">→</span>
        <span className="visually-hidden">to</span> {rowCount(execution.rowsAfter)} rows
        {done.length > 0 && <span className="muted"> · {done.join(' · ')}</span>}
        {validations !== null && validations.status !== null && (
          <>
            {' '}
            <ValidationStatusBadge summary={validations} />
          </>
        )}
      </>
    )
  }

  return (
    <>
      {execution.rowsBefore !== null && <>{rowCount(execution.rowsBefore)} rows, unchanged. </>}
      {execution.reason}
    </>
  )
}

/**
 * The refresh history: the runs, the newest first, with a way to refresh everything or some.
 * Each run says whether it covered all, some, or a single one of the transformations, how it
 * was asked to refresh, incrementally or by a reload, and how many transformations it covered. A run of several opens to what it did
 * to each of them, and a run of one names it and says what it did in its own row. It stands
 * beside the schedules, which are what Refresh opens on.
 */
export function RefreshRuns() {
  const [page, setPage] = useState(0)
  const [pageSize, setPageSize] = useState(25)
  const [opened, setOpened] = useState<ReadonlySet<string>>(new Set())
  const runs = useQuery({
    queryKey: transformationKeys.runPage(pageSize, page * pageSize),
    queryFn: () => listRuns(pageSize, page * pageSize),
    // While a run is going on, the list keeps up with it.
    refetchInterval: (query) => (query.state.data?.items.some((run) => isUnderWay(run.status)) ? 2000 : false),
  })

  const toggle = (runId: string) =>
    setOpened((was) => {
      const now = new Set(was)
      if (!now.delete(runId)) now.add(runId)
      return now
    })

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <div className="detail-title">
            <h2>Refresh history</h2>
          </div>
          <p className="muted">
            A refresh brings the tables of transformations up to date with what their inputs return now, each
            after the ones it reads. One run runs at a time.
          </p>
        </div>
        <RefreshControls />
      </header>
      <RefreshTabs />

      {runs.isPending ? (
        <Loading label="Loading the runs…" />
      ) : runs.isError ? (
        <div className="pad">
          <ErrorNote error={runs.error} onRetry={() => runs.refetch()} />
        </div>
      ) : runs.data.totalCount === 0 ? (
        <EmptyState title="Nothing has been refreshed yet">
          Pick a transformation on the left and refresh it, or refresh everything.
        </EmptyState>
      ) : (
        <div className="detail-body">
          <div className="panel">
            <table className="grid plain runs">
              <thead>
                <tr>
                  <th scope="col" className="expander"><span className="visually-hidden">Its transformations</span></th>
                  <th scope="col"><span className="th-label">Started</span></th>
                  <th scope="col"><span className="th-label">Transformations</span></th>
                  <th scope="col"><span className="th-label">Type</span></th>
                  <th scope="col"><span className="th-label">Status</span></th>
                  <th scope="col"><span className="th-label">Refreshed</span></th>
                  <th scope="col"><span className="th-label">Outcome</span></th>
                  <th scope="col"><span className="th-label">Took</span></th>
                  <th scope="col"><span className="th-label">By</span></th>
                </tr>
              </thead>
              <tbody>
                {runs.data.items.map((run) => {
                  // A run of one says what it did in its own row, so there is nothing to open.
                  const single = run.coverage === 'Single' && run.executions.length === 1 ? run.executions[0] : null
                  const opens = single === null && run.executions.length > 0
                  const open = opens && opened.has(run.id)
                  const childrenId = `run-${run.id}-transformations`

                  // Every run says how many transformations it covered. Which ones they were is what
                  // it opens to. A run of one names it, since it has nothing to open. What a run of
                  // some was asked for is said when the number is pointed at.
                  const covered = run.executions.length
                  const asked =
                    run.coverage === 'Some'
                      ? scopeText(
                          run.scope,
                          run.executions.filter((each) => each.requested).map((each) => each.transformationId),
                        )
                      : undefined
                  return (
                    <Fragment key={run.id}>
                      <tr className={open ? 'opened' : undefined}>
                        <td className="expander">
                          {opens && (
                            <button
                              type="button"
                              className={open ? 'tree-toggle open' : 'tree-toggle'}
                              aria-expanded={open}
                              aria-controls={childrenId}
                              aria-label={`The transformations of the run of ${when(run.startedAt)}`}
                              onClick={() => toggle(run.id)}
                            >
                              <ChevronRightIcon />
                            </button>
                          )}
                        </td>
                        <td>
                          <Link to={`/data-transformation/runs/${run.id}`}>{when(run.startedAt)}</Link>
                        </td>
                        <td><span className="badge">{coverageText[run.coverage]}</span></td>
                        <td><span className="badge">{run.type}</span></td>
                        <td><StatusBadge status={run.status} /></td>
                        <td className="refreshed" title={asked}>
                          {covered.toLocaleString()} {covered === 1 ? 'transformation' : 'transformations'}
                          {single && (
                            <>
                              {' · '}
                              <span className="mono">{single.transformationId}</span>
                            </>
                          )}
                        </td>
                        <td className="reason">{single ? <SingleOutcome execution={single} /> : outcome(run)}</td>
                        <td>{took(run.startedAt, run.completedAt)}</td>
                        <td>{run.requestedBy ?? '–'}</td>
                      </tr>
                      {open && (
                        <tr id={childrenId} className="run-children">
                          <td colSpan={9}>
                            <ExecutionsTable executions={run.executions} by="transformation" scope={run.scope} />
                          </td>
                        </tr>
                      )}
                    </Fragment>
                  )
                })}
              </tbody>
            </table>
          </div>
          <Pager
            page={page}
            pageSize={pageSize}
            total={runs.data.totalCount}
            noun="runs"
            onPage={setPage}
            onPageSize={(size) => {
              setPageSize(size)
              setPage(0)
            }}
          />
        </div>
      )}
    </div>
  )
}
