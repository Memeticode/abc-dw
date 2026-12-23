import { Link } from 'react-router'
import type { RefreshExecution, RefreshScope } from '../../api/transformations'
import { pathOf, validationsPathOf } from './paths'
import { useInclusionOf, type Inclusion } from './refreshPlan'
import { StatusBadge } from './StatusBadge'
import { reloadReasonText, rowCount, took, when } from './runText'
import { ValidationStatusBadge } from './ValidationBadges'
import { summaryOfExecution, summaryText } from './validationText'

interface ExecutionsTableProps {
  executions: RefreshExecution[]
  /**
   * What tells one row from the next. In a run it is the transformation, in the order the
   * run took them. In the history of one transformation it is the run, with the revision
   * the transformation was at.
   */
  by: 'transformation' | 'run'
  /** In a run, what it was asked to refresh, which says why a transformation that was not asked for is part of it. */
  scope?: RefreshScope
}

/** How a transformation that was not asked for is marked in a run, and what is said of it when that is pointed at. */
const inclusionText: Record<Exclude<Inclusion, 'chosen'>, { label: string; title: string }> = {
  upstream: {
    label: 'upstream',
    title: 'It is part of the run because a transformation that was asked for reads it, directly or through others.',
  },
  downstream: {
    label: 'downstream',
    title: 'It is part of the run because it reads a transformation that was asked for, directly or through others.',
  },
  included: {
    label: 'not asked for',
    title: 'It is part of the run because of a transformation that was asked for, which reads it or which it reads.',
  },
}

/**
 * What refreshing did to the table of each transformation: how it ended, which load it ran, how its validations
 * went when they were checked against what it published, how many rows the table held before
 * and after, how many rows the load read, added and changed, how long it took, and why when
 * it did not succeed.
 */
export function ExecutionsTable({ executions, by, scope }: ExecutionsTableProps) {
  const inclusionOf = useInclusionOf(scope, executions)
  return (
    <div className="panel">
      <table className="grid plain">
        <thead>
          <tr>
            {by === 'transformation' ? (
              <>
                <th scope="col"><span className="th-label">#</span></th>
                <th scope="col"><span className="th-label">Transformation</span></th>
              </>
            ) : (
              <th scope="col"><span className="th-label">Run</span></th>
            )}
            <th scope="col"><span className="th-label">Status</span></th>
            <th scope="col"><span className="th-label">Load</span></th>
            <th scope="col"><span className="th-label">Validations</span></th>
            {by === 'run' && <th scope="col"><span className="th-label">Revision</span></th>}
            <th scope="col" className="num"><span className="th-label">Rows before</span></th>
            <th scope="col" className="num"><span className="th-label">Rows after</span></th>
            <th scope="col" className="num"><span className="th-label">Read</span></th>
            <th scope="col" className="num"><span className="th-label">Added</span></th>
            <th scope="col" className="num"><span className="th-label">Changed</span></th>
            <th scope="col" className="num"><span className="th-label">Deleted</span></th>
            <th scope="col"><span className="th-label">Took</span></th>
            <th scope="col"><span className="th-label">Why</span></th>
          </tr>
        </thead>
        <tbody>
          {executions.map((execution) => (
            <tr key={execution.id}>
              {by === 'transformation' ? (
                <>
                  <td>{execution.position + 1}</td>
                  <td className="mono">
                    <Link to={pathOf(execution.transformationId)}>{execution.transformationId}</Link>
                    <InclusionNote inclusion={inclusionOf(execution)} />
                  </td>
                </>
              ) : (
                <td>
                  <Link to={`/data-transformation/runs/${execution.runId}`}>{when(execution.runStartedAt)}</Link>
                </td>
              )}
              <td>
                <StatusBadge status={execution.status} />
              </td>
              <td>
                <Load execution={execution} />
              </td>
              <td>
                <Validations execution={execution} />
              </td>
              {by === 'run' && <td>{execution.revision}</td>}
              <td className="num">{rowCount(execution.rowsBefore)}</td>
              <td className="num">
                <RowsAfter execution={execution} />
              </td>
              <td className="num">{rowCount(execution.rowsRead)}</td>
              <td className="num">{rowCount(execution.rowsAdded)}</td>
              <td className="num">{rowCount(execution.rowsChanged)}</td>
              <td className="num">{rowCount(execution.rowsDeleted)}</td>
              <td>{took(execution.startedAt, execution.completedAt)}</td>
              <td className="reason">{execution.reason ?? ''}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

/**
 * Which load the execution ran. One that reloaded in an incremental run says why when it is
 * pointed at, and in a word when the reason is one that could not be told beforehand: that
 * its table was empty, or its definition changed. Nothing for one that did not get as far.
 */
function Load({ execution }: { execution: RefreshExecution }) {
  if (execution.load === null) return '–'
  if (execution.reloadReason === null) return execution.load
  const why = reloadReasonText[execution.reloadReason]
  return (
    <span title={why.sentence}>
      Reload
      {execution.reloadReason !== 'NoIncrementalSql' && <span className="muted"> · {why.short}</span>}
    </span>
  )
}

/** Why a transformation that was not asked for is part of the run. Nothing for one that was. */
function InclusionNote({ inclusion }: { inclusion: Inclusion }) {
  if (inclusion === 'chosen') return null
  const { label, title } = inclusionText[inclusion]
  return (
    <span className="muted" title={title}>
      {' '}
      · {label}
    </span>
  )
}

/**
 * How the validations of the transformation went when they were checked against what the
 * execution published, with the way to how they stand now. Nothing is said for an execution
 * that published nothing, or whose validations were not all checked.
 */
function Validations({ execution }: { execution: RefreshExecution }) {
  const summary = summaryOfExecution(execution)
  if (summary === null) return '–'
  if (summary.total === 0) return <span className="muted">None</span>
  return (
    <Link className="validations-of-execution" to={validationsPathOf(execution.transformationId)} title={summaryText(summary)}>
      <ValidationStatusBadge summary={summary} />
      <span>
        {summary.errors + summary.warnings === 0
          ? `all ${summary.total.toLocaleString()} passed`
          : `${(summary.errors + summary.warnings).toLocaleString()} of ${summary.total.toLocaleString()} not passing`}
      </span>
    </Link>
  )
}

/**
 * What the table held after its turn. One that published says how many rows. One that was
 * stopped after it had counted its rows had its load undone, so it holds what it held, and
 * that is what is said. One that never looked at its table says nothing.
 */
function RowsAfter({ execution }: { execution: RefreshExecution }) {
  if (execution.rowsAfter !== null) return execution.rowsAfter.toLocaleString()
  const ended = execution.status !== 'Running' && execution.status !== 'Pending'
  return ended && execution.rowsBefore !== null ? <span className="muted">unchanged</span> : '–'
}
