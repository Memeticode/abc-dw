import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect } from 'react'
import { Link, useParams } from 'react-router'
import { ApiError } from '../../api/client'
import { cancelRun, getRun, isUnderWay, transformationKeys } from '../../api/transformations'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { ChevronLeftIcon } from '../../components/icons'
import { ExecutionsTable } from './ExecutionsTable'
import { StatusBadge } from './StatusBadge'
import { coverageText, scopeText, took, when } from './runText'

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
        <Link to="/data-transformation/runs">See the refresh runs.</Link>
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
          <Link className="back-link" to="/data-transformation/runs">
            <ChevronLeftIcon />
            Refresh history
          </Link>
          <div className="detail-title">
            <h2>Run of {when(data.startedAt)}</h2>
            <span className="badge" title="How it was asked to refresh. What each transformation did is under Load.">
              {data.type}
            </span>
            <span className="badge" title="How many of the transformations it covers">
              {coverageText[data.coverage]}
            </span>
            <StatusBadge status={data.status} />
          </div>
          <p className="muted">
            <span className="mono">{scopeText(data.scope, requested)}</span>
            {' '}· asked for by {data.requestedBy ?? 'nobody known'}
            {data.comment && <> · “{data.comment}”</>} · {going ? 'still running' : `took ${took(data.startedAt, data.completedAt)}`}
          </p>
        </div>
        {going && (
          <button
            type="button"
            className="button danger for-change"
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
          <ExecutionsTable executions={data.executions} by="transformation" scope={data.scope} />
        )}
        <p className="muted detail-note">
          Each transformation is published in a transaction of its own. One that fails leaves its table as it was,
          and the ones that read it are skipped. The rows of a table are counted before anything is done to it
          and again when its rows are published. Once they are published, the validations of the transformation
          are checked against them, and what they find stops nothing. In an incremental run, a transformation is
          reloaded when it has no incremental SQL, when its table is empty, and when its definition changed since
          its table was last published.
        </p>
      </div>
    </div>
  )
}
