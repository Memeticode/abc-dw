import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect } from 'react'
import { Link, useParams } from 'react-router'
import { ApiError } from '../../api/client'
import { cancelRun, getRun, isUnderWay, transformationKeys } from '../../api/transformations'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { ChevronLeftIcon } from '../../components/icons'
import { StatusBadge } from './StatusBadge'
import { scopeText, took, when } from './runText'

/** One refresh run: how it stands, and what each transformation of it did. It keeps up with a run that is going on. */
export function RunDetail() {
  const { runId = '' } = useParams()
  const queryClient = useQueryClient()
  const run = useQuery({
    queryKey: transformationKeys.run(runId),
    queryFn: () => getRun(runId),
    refetchInterval: (query) => (query.state.data && isUnderWay(query.state.data.status) ? 1500 : false),
  })
  const cancel = useMutation({
    mutationFn: () => cancelRun(runId),
    onSuccess: (asked) => queryClient.setQueryData(transformationKeys.run(runId), asked),
  })

  // Once the run has ended, what the lists say of its transformations is out of date.
  const status = run.data?.status
  useEffect(() => {
    if (status !== undefined && !isUnderWay(status)) {
      void queryClient.invalidateQueries({ queryKey: transformationKeys.all })
      void queryClient.invalidateQueries({ queryKey: transformationKeys.runs, predicate: (query) => query.queryKey[1] === 'page' })
    }
  }, [status, queryClient])

  if (run.isPending) {
    return <Loading label="Loading the run…" />
  }

  if (run.isError) {
    return run.error instanceof ApiError && run.error.status === 404 ? (
      <EmptyState title="There is no such run">
        <Link to="/data-transformation">See the refresh runs.</Link>
      </EmptyState>
    ) : (
      <div className="pad">
        <ErrorNote error={run.error} onRetry={() => run.refetch()} />
      </div>
    )
  }

  const data = run.data
  const going = isUnderWay(data.status)
  const requested = data.executions.filter((each) => each.requested).map((each) => each.transformationId)

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <Link className="back-link" to="/data-transformation">
            <ChevronLeftIcon />
            Refresh history
          </Link>
          <div className="detail-title">
            <h2>Run of {when(data.startedAt)}</h2>
            <StatusBadge status={data.status} />
          </div>
          <p className="muted">
            <span className="mono">{scopeText(data.scope, requested)}</span>
            {data.reload && ' · reload'} · asked for by {data.requestedBy ?? 'nobody known'}
            {data.comment && <> · “{data.comment}”</>} · {going ? 'still running' : `took ${took(data.startedAt, data.completedAt)}`}
          </p>
        </div>
        {going && (
          <button
            type="button"
            className="button danger"
            disabled={cancel.isPending || data.cancelRequestedAt !== null}
            onClick={() => cancel.mutate()}
          >
            {data.cancelRequestedAt !== null ? 'Cancelling…' : 'Cancel run'}
          </button>
        )}
      </header>

      <div className="detail-body">
        {cancel.isError && <ErrorNote error={cancel.error} />}
        {going && data.cancelRequestedAt !== null && (
          <div className="note warning" role="status">
            <p>
              The run was asked to stop. It stops within a few seconds: the load it is at is undone, and what it
              published before that stays.
            </p>
          </div>
        )}
        {data.executions.length === 0 ? (
          <p className="muted">There was nothing to refresh: no transformation was registered.</p>
        ) : (
          <div className="panel">
            <table className="grid plain">
              <thead>
                <tr>
                  <th scope="col"><span className="th-label">#</span></th>
                  <th scope="col"><span className="th-label">Transformation</span></th>
                  <th scope="col"><span className="th-label">Status</span></th>
                  <th scope="col"><span className="th-label">Rows read</span></th>
                  <th scope="col"><span className="th-label">Added</span></th>
                  <th scope="col"><span className="th-label">Changed</span></th>
                  <th scope="col"><span className="th-label">Took</span></th>
                  <th scope="col"><span className="th-label">Why</span></th>
                </tr>
              </thead>
              <tbody>
                {data.executions.map((execution) => (
                  <tr key={execution.id}>
                    <td>{execution.position + 1}</td>
                    <td className="mono">
                      <Link to={`/data-transformation/transformations/${encodeURIComponent(execution.transformationId)}`}>
                        {execution.transformationId}
                      </Link>
                      {!execution.requested && <span className="muted" title="It is part of the run because a transformation that was asked for reads it."> · read by another</span>}
                    </td>
                    <td><StatusBadge status={execution.status} /></td>
                    <td>{execution.rowsRead?.toLocaleString() ?? '–'}</td>
                    <td>{execution.rowsAdded?.toLocaleString() ?? '–'}</td>
                    <td>{execution.rowsChanged?.toLocaleString() ?? '–'}</td>
                    <td>{took(execution.startedAt, execution.completedAt)}</td>
                    <td className="reason">{execution.reason ?? ''}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        <p className="muted detail-note">
          Each transformation is published in a transaction of its own. One that fails leaves its table as it was,
          and the ones that read it are skipped.
        </p>
      </div>
    </div>
  )
}
