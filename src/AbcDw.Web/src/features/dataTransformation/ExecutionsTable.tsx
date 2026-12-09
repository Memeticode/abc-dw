import { Link } from 'react-router'
import type { RefreshExecution } from '../../api/transformations'
import { pathOf } from './paths'
import { StatusBadge } from './StatusBadge'
import { rowCount, took, when } from './runText'

interface ExecutionsTableProps {
  executions: RefreshExecution[]
  /**
   * What tells one row from the next. In a run it is the transformation, in the order the
   * run took them. In the history of one transformation it is the run, with the revision
   * the transformation was at.
   */
  by: 'transformation' | 'run'
}

/**
 * What refreshing did to the table of each transformation: how it ended, how many rows the
 * table held before and after, how many rows the load read, added and changed, how long it
 * took, and why when it did not succeed.
 */
export function ExecutionsTable({ executions, by }: ExecutionsTableProps) {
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
            {by === 'run' && <th scope="col"><span className="th-label">Revision</span></th>}
            <th scope="col" className="num"><span className="th-label">Rows before</span></th>
            <th scope="col" className="num"><span className="th-label">Rows after</span></th>
            <th scope="col" className="num"><span className="th-label">Read</span></th>
            <th scope="col" className="num"><span className="th-label">Added</span></th>
            <th scope="col" className="num"><span className="th-label">Changed</span></th>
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
                    {!execution.requested && (
                      <span
                        className="muted"
                        title="It is part of the run because a transformation that was asked for depends on it."
                      >
                        {' '}
                        · a dependency
                      </span>
                    )}
                  </td>
                </>
              ) : (
                <td>
                  <Link to={`/data-transformation/runs/${execution.runId}`}>{when(execution.runStartedAt)}</Link>
                </td>
              )}
              <td>
                <StatusBadge status={execution.status} />
                {execution.reloaded && (
                  <span className="badge reloaded" title="Its table was emptied before it was loaded.">
                    Reloaded
                  </span>
                )}
              </td>
              {by === 'run' && <td>{execution.revision}</td>}
              <td className="num">{rowCount(execution.rowsBefore)}</td>
              <td className="num">
                <RowsAfter execution={execution} />
              </td>
              <td className="num">{rowCount(execution.rowsRead)}</td>
              <td className="num">{rowCount(execution.rowsAdded)}</td>
              <td className="num">{rowCount(execution.rowsChanged)}</td>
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
 * What the table held after its turn. One that published says how many rows. One that was
 * stopped after it had counted its rows had its load undone, so it holds what it held, and
 * that is what is said. One that never looked at its table says nothing.
 */
function RowsAfter({ execution }: { execution: RefreshExecution }) {
  if (execution.rowsAfter !== null) return execution.rowsAfter.toLocaleString()
  const ended = execution.status !== 'Running' && execution.status !== 'Pending'
  return ended && execution.rowsBefore !== null ? <span className="muted">unchanged</span> : '–'
}
