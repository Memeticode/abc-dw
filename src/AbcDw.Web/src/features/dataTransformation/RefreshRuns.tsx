import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import { isUnderWay, listRuns, transformationKeys, type RefreshRun } from '../../api/transformations'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { Pager } from '../../components/Pager'
import { RefreshControls } from './RefreshControls'
import { StatusBadge } from './StatusBadge'
import { scopeText, took, when } from './runText'

/** How many of a run's transformations ended each way, in words. */
function outcome(run: RefreshRun): string {
  const count = (status: string) => run.executions.filter((execution) => execution.status === status).length
  const parts = [
    [count('Succeeded'), 'succeeded'],
    [count('Failed'), 'failed'],
    [count('Skipped'), 'skipped'],
    [count('Cancelled'), 'cancelled'],
    [count('Interrupted'), 'interrupted'],
    [count('Running') + count('Pending'), 'to go'],
  ] as const
  const said = parts.filter(([n]) => n > 0).map(([n, word]) => `${n} ${word}`)
  return said.length === 0 ? 'Nothing to refresh' : said.join(', ')
}

/** The refresh history: the runs, the newest first, with a way to refresh everything. This is what the feature opens on. */
export function RefreshRuns() {
  const [page, setPage] = useState(0)
  const [pageSize, setPageSize] = useState(25)
  const runs = useQuery({
    queryKey: transformationKeys.runPage(pageSize, page * pageSize),
    queryFn: () => listRuns(pageSize, page * pageSize),
    // While a run is going on, the list keeps up with it.
    refetchInterval: (query) => (query.state.data?.items.some((run) => isUnderWay(run.status)) ? 2000 : false),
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
            <table className="grid plain">
              <thead>
                <tr>
                  <th scope="col"><span className="th-label">Started</span></th>
                  <th scope="col"><span className="th-label">Status</span></th>
                  <th scope="col"><span className="th-label">Refreshed</span></th>
                  <th scope="col"><span className="th-label">Outcome</span></th>
                  <th scope="col"><span className="th-label">Took</span></th>
                  <th scope="col"><span className="th-label">By</span></th>
                </tr>
              </thead>
              <tbody>
                {runs.data.items.map((run) => (
                  <tr key={run.id}>
                    <td>
                      <Link to={`/data-transformation/runs/${run.id}`}>{when(run.startedAt)}</Link>
                    </td>
                    <td><StatusBadge status={run.status} /></td>
                    <td className="mono">
                      {scopeText(run.scope, run.executions.filter((each) => each.requested).map((each) => each.transformationId))}
                      {run.reload && <span className="muted"> · reload</span>}
                    </td>
                    <td>{outcome(run)}</td>
                    <td>{took(run.startedAt, run.completedAt)}</td>
                    <td>{run.requestedBy ?? '–'}</td>
                  </tr>
                ))}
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
