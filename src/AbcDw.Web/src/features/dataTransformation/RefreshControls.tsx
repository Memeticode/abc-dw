import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { useNavigate } from 'react-router'
import { startRefresh, transformationKeys, type RefreshRun } from '../../api/transformations'
import { ErrorNote } from '../../components/Feedback'
import { RefreshSelectionDialog } from './RefreshSelectionDialog'

interface RefreshControlsProps {
  /** The transformation to refresh. Without one, the controls refresh everything, or the transformations that are chosen. */
  transformationId?: string
  /** Whether the transformation depends on others, which can then be refreshed before it. */
  hasUpstream?: boolean
}

/**
 * Starts a refresh and goes to its run: of one transformation, by itself or with its
 * dependencies, or, where no transformation is given, of everything or of some that are
 * chosen. A refresh that cannot start, because another is going on, says so here in the
 * words of the server.
 */
export function RefreshControls({ transformationId, hasUpstream = false }: RefreshControlsProps) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [withUpstream, setWithUpstream] = useState(false)
  const [reload, setReload] = useState(false)
  const [choosing, setChoosing] = useState(false)

  // What the lists say of the transformations and the runs is out of date once a run has started.
  const started = (run: RefreshRun) => {
    void queryClient.invalidateQueries({ queryKey: transformationKeys.all })
    void queryClient.invalidateQueries({ queryKey: transformationKeys.runs })
    void navigate(`/data-transformation/runs/${run.id}`)
  }

  const start = useMutation({
    mutationFn: () =>
      startRefresh(
        transformationId === undefined
          ? { all: true, reload }
          : { transformationIds: [transformationId], withUpstream: hasUpstream && withUpstream, reload },
      ),
    onSuccess: started,
  })

  return (
    <div className="refresh-controls">
      <div className="refresh-options">
        {hasUpstream && (
          <label title="Refresh every transformation it depends on first, directly or through others.">
            <input type="checkbox" checked={withUpstream} onChange={(event) => setWithUpstream(event.target.checked)} />
            With its dependencies
          </label>
        )}
        <label title="Empty each table before it is loaded, so that it holds exactly what its input returns. A refresh by itself keeps rows that have left the input.">
          <input type="checkbox" checked={reload} onChange={(event) => setReload(event.target.checked)} />
          Reload
        </label>
        {transformationId === undefined && (
          <button type="button" className="button" disabled={start.isPending} onClick={() => setChoosing(true)}>
            Refresh some…
          </button>
        )}
        <button type="button" className="button primary" disabled={start.isPending} onClick={() => start.mutate()}>
          {start.isPending ? 'Starting…' : transformationId ? 'Refresh' : 'Refresh everything'}
        </button>
      </div>
      {start.isError && <ErrorNote error={start.error} />}
      {choosing && (
        <RefreshSelectionDialog
          reload={reload}
          onClose={() => setChoosing(false)}
          onStarted={(run) => {
            setChoosing(false)
            started(run)
          }}
        />
      )}
    </div>
  )
}
