import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { useNavigate } from 'react-router'
import { startRefresh, transformationKeys } from '../../api/transformations'
import { ErrorNote } from '../../components/Feedback'

interface RefreshControlsProps {
  /** The transformation to refresh, or nothing to refresh every one. */
  transformationId?: string
  /** Whether the transformation reads others, which can then be refreshed before it. */
  hasUpstream?: boolean
}

/**
 * Starts a refresh and goes to its run. A refresh that cannot start, because another is
 * going on, says so here in the words of the server.
 */
export function RefreshControls({ transformationId, hasUpstream = false }: RefreshControlsProps) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [withUpstream, setWithUpstream] = useState(false)
  const [reload, setReload] = useState(false)

  const start = useMutation({
    mutationFn: () => startRefresh({ transformationId, withUpstream: hasUpstream && withUpstream, reload }),
    onSuccess: (run) => {
      void queryClient.invalidateQueries({ queryKey: transformationKeys.all })
      void queryClient.invalidateQueries({ queryKey: transformationKeys.runs })
      navigate(`/data-transformation/runs/${run.id}`)
    },
  })

  return (
    <div className="refresh-controls">
      <div className="refresh-options">
        {hasUpstream && (
          <label title="Refresh every transformation it reads first, directly or through others.">
            <input type="checkbox" checked={withUpstream} onChange={(event) => setWithUpstream(event.target.checked)} />
            With what it reads
          </label>
        )}
        <label title="Empty each table before it is loaded, so that it holds exactly what its input returns. A refresh by itself keeps rows that have left the input.">
          <input type="checkbox" checked={reload} onChange={(event) => setReload(event.target.checked)} />
          Reload
        </label>
        <button type="button" className="button primary" disabled={start.isPending} onClick={() => start.mutate()}>
          {start.isPending ? 'Starting…' : transformationId ? 'Refresh' : 'Refresh everything'}
        </button>
      </div>
      {start.isError && <ErrorNote error={start.error} />}
    </div>
  )
}
