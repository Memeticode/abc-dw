import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { useNavigate } from 'react-router'
import { transformationKeys, type RefreshRun } from '../../api/transformations'
import { RefreshDialog } from './RefreshDialog'

/**
 * The button that asks for a refresh, which opens the dialog that says what to refresh and
 * how, and goes to the run once it has started. On the page of a transformation that one is
 * chosen when the dialog opens. Elsewhere every transformation is, since refreshing
 * everything is what is wanted there most often.
 */
export function RefreshControls({ transformationId }: { transformationId?: string }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [asking, setAsking] = useState(false)

  return (
    <div className="refresh-controls">
      <button type="button" className="button primary for-change" onClick={() => setAsking(true)}>
        Refresh…
      </button>
      {asking && (
        <RefreshDialog
          chosenAtFirst={transformationId === undefined ? 'all' : [transformationId]}
          onClose={() => setAsking(false)}
          onStarted={(run: RefreshRun) => {
            setAsking(false)
            // What the lists say of the transformations and the runs is out of date once a run has started.
            void queryClient.invalidateQueries({ queryKey: transformationKeys.all })
            void queryClient.invalidateQueries({ queryKey: transformationKeys.runs })
            void navigate(`/data-transformation/runs/${run.id}`)
          }}
        />
      )}
    </div>
  )
}
